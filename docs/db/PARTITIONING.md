# MSSQL 저장 설계 — 마이그레이션 · 인덱스 · 파티션 · 집계 SP

> 개인 프로젝트 / 가상 공장. 수치는 `docs/perf/MEASUREMENT_INGEST.md` 의 실측값과 FACTORY.md 의 가정(일 3,200셀)에서 나온 것만 쓴다.

## 1. 스키마 관리
| 항목 | 방식 | 이유 |
|---|---|---|
| 스키마 생성 | EF Core 마이그레이션(`Mes.Infrastructure/Persistence/Migrations`) — MSSQL 전용 | 운영 DB 변경을 코드 리뷰·CI 로 추적. SQLite(단위 테스트·데모)는 `EnsureCreated` |
| 마이그레이션 누락 | `SummaryTests.EF_모델과_마이그레이션_스냅샷이_같다_마이그레이션_누락_감지` | 엔터티만 바꾸고 마이그레이션을 안 만들면 DB 없이도 CI 실패 |
| 저장 프로시저 | 마이그레이션의 `migrationBuilder.Sql(CREATE OR ALTER …)` | 스키마와 같은 버전으로 배포·롤백(Down = DROP) |
| 파티션 | `db/sql/measurement_partitioning.sql` (마이그레이션 '이후' 운영 스크립트) | 파티션은 EF 모델 밖의 물리 설계. 경계 관리(SPLIT/MERGE)는 월 단위 운영 작업 |
| 동시성 | `RowVersion`(rowversion) — WorkOrder·DowntimeEvent·Recipe 등 사람이 동시에 고치는 엔터티 | 두 사람이 같은 비가동에 사유 입력 → 뒤 저장은 `DbUpdateConcurrencyException`(MsSql 테스트). API 에서 409 로 변환(28단계) |
| 시간 | `datetimeoffset` (SQLite 는 UTC ticks), `TimeSpan` 은 전 제공자 ticks(bigint) | MSSQL `time` 은 24h 미만 → 에이징 72h 저장 실패(22단계 실측 중 발견, 회귀 테스트 있음) |

## 2. 큰 테이블과 증가량(가정 기반 계산)
| 테이블 | 하루 행 수 | 근거 |
|---|---|---|
| MeasurementPoint | 약 690만 | 100 트레이/일 × 69,152 포인트(곡선 10초 간격, 22단계 실측 파일) |
| CellHistory | 약 1.6만 | 3,200셀 × 공정 5단계 |
| ProductionCount / DowntimeEvent | 수백 | 사이클·정지 단위 |

MeasurementPoint 는 행당 약 181B(22단계 실측: 데이터+인덱스) → **하루 약 1.25GB, 90일 보관 시 약 110GB**. 이 표 하나가 DB 크기의 대부분이라 파티션·압축·보관 정책은 이 표를 기준으로 정한다. CellHistory 는 10년치도 수십 GB 미만이라 파티션하지 않는다(인덱스만).

## 3. 인덱스
| 인덱스 | 쿼리 | 비고 |
|---|---|---|
| MeasurementPoint (CellId, At) | 셀 곡선 조회(불량 셀 분석) | 파티션 정렬(At 포함) |
| CellHistory (CellId, Seq) 고유 / (EquipmentId, At) INCLUDE(CellId, Type, OperationCode) / (TrayId, At) INCLUDE(같음) / (RecipeCode, RecipeVersion) | 역추적 / 정방향(설비·기간, 트레이, 레시피 버전) | INCLUDE 는 24단계 실측으로 추가(docs/perf/TRACE_QUERY.md) |
| CellTraceSummary (FormationEquipmentId, FormationStartedAt) INCLUDE(Grade, Status, RecipeVersion) 외 3개 | 설비·기간별 등급 분포, 리콜 목록 | 24단계 요약 테이블 |
| ProductionCount (EquipmentId, At) | OEE · 일별 요약 | |
| DowntimeEvent (EquipmentId, StartedAt) | OEE · 비가동 입력 화면 | |
| OutboxMessage (Status, NextAttemptAt) | 아웃박스 폴링(27단계) | |

## 4. MeasurementPoint 월 파티션
- 함수: `pf_MeasurementMonth (datetimeoffset(7)) RANGE RIGHT` — 경계 = 매월 1일 00:00 **UTC**. 생산일(KST 08:00) 경계와 다르지만 보관 단위가 '월'이라 9시간 차이는 의미 없다(보관 기간을 하루 넉넉히 잡는다).
- 정렬(aligned) 인덱스: 클러스터드 PK 를 `(Id) → (Id, At)` 로 바꾸고 보조 인덱스도 같은 스킴에 둔다. SWITCH 의 전제 조건.
  - 트레이드오프: EF 모델의 키(Id)와 물리 PK 가 다르다. EF 는 Id 로만 찾으므로 동작에는 문제 없고, 이 표를 건드리는 새 마이그레이션은 스크립트 재적용을 고려해야 한다(문서화로 관리).
- `PAGE` 압축: 측정값은 반복이 많아 압축 이득이 크다고 예상하지만 **압축률은 미측정**(24단계 측정 후보).
- 운영 절차:
  1. 매월 말 `EXEC dbo.usp_MeasurementPartition_SplitMonth @Month = '<다다음 달>'` (빈 파티션 분할 = 메타데이터 작업)
  2. 보관 기간이 지난 달: `EXEC dbo.usp_MeasurementPartition_SwitchOut @Month = '<그 달>', @Truncate = 0` → 스테이징 테이블(MeasurementPoint_Switch)을 gzip CSV 로 아카이브(22단계 FileMeasurementArchive 형식) → `TRUNCATE` → 다음 달 처리
  3. 스테이징에 남은 데이터가 있으면 SP 가 THROW(아카이브 전 덮어쓰기 방지)
- 효과: 22단계 보관 정책은 `DELETE`(일·설비 단위, 로그 대량 발생)였다. 파티션이 있으면 한 달치 제거가 SWITCH(메타데이터) + TRUNCATE 로 끝난다. **소요 시간 비교는 미측정** — 테스트는 정확성(그 달만 비고 다른 달·경계 행은 그대로)만 확인한다.
- 검증: `SqlServerTests.파티션_SWITCH_OUT은_그달만_비우고_다른달과_인덱스_조회는_그대로다` (KST 12-01 08:30 행이 UTC 기준 11월 파티션에 들어가는 경계 사례 포함).

## 5. 일별 집계 저장 프로시저
`dbo.usp_BuildDailyProductionSummary @Day, @AsOf` → `DailyProductionSummary(Day, EquipmentId, Cycles, GoodCycles, DowntimeEvents, DowntimeSeconds, NoReasonDowntimeSeconds, BuiltAt)`

- 규칙: 생산일 = KST 08:00 시작, 비가동은 생산일 창으로 자르고 열린 비가동은 `@AsOf` 까지, 소수 초는 절사, 같은 날 재실행은 교체(멱등).
- **업무 규칙의 기준은 C#(LinqDailySummaryBuilder)이다.** SP 는 집합 연산만 맡고, 결과가 같다는 것을 테스트로 고정한다:
  - SQLite: `SummaryTests.LINQ_일별요약은_…` = 손으로 계산한 기대 문자열
  - MSSQL: `SqlServerTests.일별요약_저장프로시저는_LINQ_기준구현과_같은_결과를_낸다` = LINQ 결과 = 같은 기대 문자열
- 레거시(AS-IS)와의 차이: 레거시 SP 는 규칙이 SP 안에만 있고 테스트가 없었다(AS_IS.md AS-09). 여기서는 같은 규칙이 C# 에 있고 SP 는 '빠른 복제본'이며, 어긋나면 CI 가 실패한다. 25단계 레거시 마이그레이션에서 반대 방향(SP → 도메인)을 다룬다.
- DI: SQL Server 이면 `SqlServerDailySummaryBuilder`, 아니면 `LinqDailySummaryBuilder` (`AddMesCore`).

## 6. 테스트 실행
```bash
export MES_MSSQL_CONNECTION="Server=localhost,1433;User Id=sa;Password=<환경변수로>;TrustServerCertificate=True;Database=master"
dotnet test tests/Mes.Infrastructure.Tests --filter Category=MsSql
```
테스트마다 고유 DB 를 만들고(마이그레이션 적용 + 시드) 끝나면 지운다. 환경변수가 없으면 Skip.
