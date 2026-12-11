# 원시 측정 데이터 수집·저장 처리량 (22단계, 실측)

> **개인 프로젝트 / 가상 공장.** 아래 수치는 이 저장소의 `tools/Mes.PerfLab` 으로 **개발 컨테이너에서 실제로 측정한 값**입니다.
> 운영 서버 성능을 뜻하지 않습니다. 같은 명령으로 다시 측정할 수 있습니다.

## 1. 데이터 규모(가정 → 계산)

| 항목 | 값 | 근거 |
|---|---|---|
| 샘플링 간격 | 10초 | 가정(충방전기 결과 파일) |
| 셀당 포인트 | 2,161 | 360분 × 6 + 1 |
| 트레이당 포인트 | 69,152 | × 32셀 |
| 일 처리 트레이 | 100 | FACTORY.md 목표(3,200셀/일) |
| **일 포인트** | **약 692만** | 계산 |
| 평균 유입 | 약 80 pts/s | 계산 |
| 피크 유입(가정) | 약 920 pts/s | 충방전기 4대가 5분 안에 동시에 끝나는 경우(4 × 69,152 ÷ 300s) |
| 1일 장애 후 밀린 양 | 약 692만 | 따라잡기 시간 = 처리량 결정 요인 |

## 2. 측정 환경

- 4코어 리눅스 컨테이너(공유 자원), .NET 8.0, Release 빌드
- SQLite: 로컬 파일, WAL
- MSSQL: 같은 컨테이너 호스트의 SQL Server 2022 Docker(기본 설정, 데이터·로그 같은 디스크)
- 입력: 시뮬레이터가 만든 결과 파일 5개(트레이 5개, 345,760 포인트, 11MB)
- 요청 단위 DbContext(API 와 같은 조건), 배치마다 멱등 키·셀 요약 갱신 포함

## 3. 결과 (2026-12-11 측정)

| 구간 | 배치 5,000 | 배치 20,000 |
|---|---|---|
| ① 수집기: 파일 파싱 → 배치 DTO (MES 호출 없음) | 790,767 ~ 1,030,610 pts/s | 756,942 pts/s |
| ② MES 저장, SQLite, EF AddRange | 26,676 pts/s (배치당 185ms) | 25,211 pts/s (686ms) |
| ② MES 저장, MSSQL, EF AddRange | 11,445 pts/s (배치당 432ms) | 10,365 pts/s (1,668ms) |
| ③ MES 저장, MSSQL, **SqlBulkCopy** | **89,581 pts/s** (배치당 55ms) | **95,636 pts/s** (181ms) |

재현:
```bash
dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider sqlite --trays 5 --batch 5000
```
```bash
MES_MSSQL_CONNECTION="Server=localhost,1433;User Id=sa;Password=<환경변수로>;TrustServerCertificate=True;Database=mes_perf" dotnet run -c Release --project tools/Mes.PerfLab -- ingest --provider mssql --trays 5
```

### 저장 공간 (MSSQL, 실측)
- `sp_spaceused 'MeasurementPoint'` (345,760행): 데이터 35,928KB + 인덱스 25,280KB → **행당 약 181바이트**(인덱스 포함)
- 일 692만 행 → **약 1.25GB/일**, 90일 → **약 112GB** (계산)
- 결과 파일(CSV) 기준: 포인트당 34.7바이트, gzip(-6) 후 9.5바이트 → **압축률 약 27%** (실측, 파일 1개)

## 4. 해석과 결정

1. **병목은 수집기가 아니라 DB 쓰기**: 파싱은 저장보다 약 10~90배 빠르다. 수집기 쪽 최적화는 지금 필요 없다.
2. **EF AddRange 로도 평균·피크 유입은 감당**(MSSQL 11,445 pts/s ≫ 피크 920 pts/s). 하지만 **장애 후 따라잡기**에서 차이가 난다:
   하루치(692만) 적재 시간 — EF 약 10분 / SqlBulkCopy 약 77초(계산). 따라잡는 동안 일반 이벤트 처리와 DB 를 나눠 쓰므로 벌크가 안전.
   → MSSQL 운영은 `SqlBulkMeasurementWriter`, SQLite(테스트·로컬)는 EF (`IMeasurementWriter` 로 교체).
3. **배치 크기**: 5,000 → 20,000 으로 늘려도 처리량은 거의 같고 배치당 지연·메모리만 커짐 → 기본 5,000.
4. **저장 공간이 실제 제약**: 90일 112GB 는 원시 데이터만으로 과함 → 보관 정책 필요(§5). 개선 여지: CellId(문자열) 대신 정수 대리키, 압축(PAGE/columnstore) — 23단계 파티션 전략에서 다룸.

## 5. 원본 보관 정책 (구현: `MeasurementRetentionService`)

| 계층 | 기간 | 위치 | 용도 |
|---|---|---|---|
| 셀 요약(`CellMeasurement`) | 영구 | DB | 등급·역추적·SPC (원본이 지워져도 남음) |
| 원시 포인트(`MeasurementPoint`) | 90일(설정) | DB | 불량 분석에서 곡선 비교 |
| 보관 파일 | 장기(사내 정책) | `{root}/yyyy/MM/dd/{설비}.csv.gz` | 고객 클레임 등 드문 조회 — 파일을 읽어 복원 |

- 순서: **파일 쓰기(임시 파일 → rename) 완료 → 그 범위만 DB 삭제**. 중간에 실패해도 '파일에도 DB 에도 없는' 포인트는 생기지 않는다(테스트).
- 다시 실행해도 안전(이미 옮긴 범위는 DB 에 없음).
- ⚠️ 이 프로젝트는 파일 보관 후 오브젝트 스토리지 이관·수명 주기는 범위 밖(설계 메모만).
