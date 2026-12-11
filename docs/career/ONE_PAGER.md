# 2차전지 화성 공장 MES 현대화 — 1페이지 요약

> **개인 프로젝트 / 가상 공장.** 실제 회사·공장·데이터가 아니고 실무 경력이 아니다. 숫자 옆 괄호는 실측·가정·시뮬레이션 구분이다. 코드는 AI 코딩 에이전트가 구현했고, 문제 정의·순서·완료 기준·검토는 본인이 했다.

**한 문장.** 레거시(WinForms + 저장 프로시저 + 수기 일보)로 운영되는 가상 화성 공장의 문제 13개를 숫자로 정의하고, 설비 → 수집 → MES → ERP 전 구간을 .NET 8·Next.js·MSSQL로 다시 설계해 테스트·실측·시뮬레이션으로 확인했다.

## 문제(AS-IS 상위 5개, 기준값은 가정)
| 문제 | 지표(기준값) |
|---|---|
| AS-01 실적·비가동 수기 → 하루 늦은 가시성 | D+1(평균 18 h) |
| AS-02 비가동 사유 미기록 → OEE 신뢰도 낮음 | 기록률 55 % / 미분류 45 % |
| AS-04 셀 역추적에 몇 시간 | 클레임 1건 3 h |
| AS-05 레시피 오설정을 사후 발견 | 평균 2.5 일 / 1회 2,000셀 |
| AS-09 SP에 업무 규칙 분산 → 테스트 불가 | 커버리지 0 % / 분기 3건 회귀 |

## 결정(ADR 상위 5개)
- **ADR-003** 설비 이벤트는 at-least-once(디스크 버퍼) + 멱등 키 — 정확히 한 번을 분산 트랜잭션 없이.
- **ADR-004** 시작 허가는 fail-safe — MES 무응답이면 설비는 기다린다(유실·우회 대신 성능 손실).
- **ADR-005** ERP 송신은 트랜잭셔널 아웃박스, 순서는 품목별, 실패 판정은 누적 시간 창.
- **ADR-010** 셀 이력 append-only, 요약 테이블은 리포트 전용(리워크 경로를 잃으므로 역추적에 안 씀).
- **ADR-015** 레거시 전환은 특성화 + Parallel Run, 설명 못 하는 차이가 있으면 전환 차단.

## 결과
- 셀 역추적 213 ms → 0.8 ms(실측, 인덱스) — [TRACE_QUERY](../perf/TRACE_QUERY.md)
- 측정값 적재 EF 11,445 → SqlBulkCopy 89,581 pts/s(실측) — [MEASUREMENT_INGEST](../perf/MEASUREMENT_INGEST.md)
- Parallel Run 10,016셀, 불일치 121건 모두 설명, 설명 안 됨 0(시뮬레이션) — [MIGRATION](../MIGRATION.md)
- 비가동 기록률 57.2 % → 96.1 %, 미분류 41.8 % → 10.5 %(목표 5 % 미달, 시뮬레이션) — [RESULTS](../business/RESULTS.md)
- 레시피 오설정 영향 7,296셀 → 0(범위 밖 오설정만, 시뮬레이션) — [RESULTS](../business/RESULTS.md)
- .NET 테스트 585개, 라인 커버리지 Domain 90.9 %·Application 97.4 %(실측) — [report](../../report.md)

## 기술
.NET 8 · ASP.NET Core · EF Core(MSSQL / SQLite) · SignalR · Next.js · WinForms(MVP) · Modbus TCP 직접 구현 · OPC UA · Playwright · GitHub Actions(백엔드·MSSQL·웹·windows)

## 링크
저장소 [ 짧은 URL 자리 ] · 데모 GIF와 실행 방법은 README · 판단 기록은 docs/DECISIONS.md
