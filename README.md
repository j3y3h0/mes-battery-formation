# 2차전지 화성(Formation) 공장 MES 현대화

가상 2차전지 **화성 공장의 MES**를 처음부터 다시 만들었습니다. 데이터는 **가상 PLC(Modbus TCP / OPC UA) → 수집기 → .NET 8 MES → 웹·현장 단말** 순서로 흐릅니다. 출발점은 레거시(WinForms + 저장 프로시저 + 수기 엑셀)의 **AS-IS 문제 13개**([AS_IS](docs/business/AS_IS.md))입니다.

> **가상 공장 시뮬레이션.** 실제 회사·실제 데이터가 아니고 모든 수치는 측정값·가정값·시뮬레이션 값 중 무엇인지 출처를 표시한다.

[![CI](https://github.com/j3y3h0/mes-battery-formation/actions/workflows/ci.yml/badge.svg)](https://github.com/j3y3h0/mes-battery-formation/actions/workflows/ci.yml)

## DB와 Docker 없이 로컬 실행

.NET 8 SDK, Node.js 20 이상, Python 3.10 이상이 필요합니다. Copilot 연동 시 uv와 Python 3.12를 준비합니다.
저장소 루트에서 아래 명령 중 하나를 실행하고 [로그인 화면](http://127.0.0.1:5300/login)에서 sv.choi를 선택합니다.

```sh
# Formation 단독
python scripts/local_demo.py

# 옆 폴더에 Copilot 저장소가 있을 때
python scripts/local_demo.py --copilot ../mes-battery-copilot
```

실행 명령 뒤에 `--scenario normal`(정상 생산), `--scenario spike`(불량 급증), `--scenario fault`(설비 고장), `--scenario stale`(설비 통신 지연)을 선택해서 붙일 수 있습니다. 생략하면 기존 종합 데모가 실행됩니다.
네 시나리오를 순서대로 점검하고 종료하려면 `--scenario` 대신 `--check-all`을 붙입니다. Copilot 연동 시 교대 인수인계 초안의 설비 상태와 전체 라인 품질 인용까지 확인합니다.

종료하면 임시 데이터가 사라집니다. [가상 공장 사용법, 자동 점검과 고도화 순서](docs/LOCAL_DEMO.md)를 참고하세요.

## 핵심 숫자
- 셀 역추적 **213 ms → 0.8 ms**(실측, 90일 346만 행 규모의 합성 이력, 인덱스 하나) — [perf/TRACE_QUERY](docs/perf/TRACE_QUERY.md)
- 측정값 적재(MSSQL) EF **11,445 pts/s → SqlBulkCopy 89,581 pts/s**(실측) — [perf/MEASUREMENT_INGEST](docs/perf/MEASUREMENT_INGEST.md)
- 통신·MES 장애 중에도 설비 데이터 유실 **0**(장애 재현 테스트: 디스크 버퍼·ACK·멱등 키) — [ARCHITECTURE](docs/ARCHITECTURE.md) · [RUNBOOK](docs/ops/RUNBOOK.md)
- 레거시 등급 판정 Parallel Run **10,016셀**: 불일치 121건을 모두 설명했고, 설명 안 된 불일치 **0**(시뮬레이션) — [MIGRATION](docs/MIGRATION.md)
- .NET 테스트 **603개** 통과, 커버리지 Domain **91.2 %**·Application **97.6 %**(실측) — [report](report.md)

## 실행
```bash
scripts/demo.sh   # 가상 PLC → 수집기 → MES API → 웹
```
- 필요한 것: .NET 8 SDK, Node 20+. 옵션: `--seed 34 --speed 60 --no-web`
- 웹: http://localhost:3000
  - 로그인 계정: `sv.choi`(반장), `op.park`(작업자), `qa.lee`(품질), `admin.it`(관리자)
- API: http://localhost:5000/swagger
- Docker만 있으면 `docker compose up --build`로 실행할 수 있습니다.
- 자세한 내용: [docs/DEMO.md](docs/DEMO.md)
- [MES Copilot 패널 연결](docs/DEMO.md#mes-copilot-패널) — 기존 MES 로그인으로 설비·절차서를 조회하고 인용된 근거를 확인합니다.

<img src="docs/screenshots/demo.gif" alt="데모(25초): 로그인 → 현황판 실시간 갱신 → 셀 역추적 → 레시피 승인(4-eyes) → OEE·SPC" width="760">

데모 25초(시뮬레이션 데이터): 로그인 → 현황판 실시간 갱신 → 셀 역추적 → 레시피 승인(4-eyes) → OEE·SPC. 원본은 [webm](docs/screenshots/demo.webm), 재현 방법은 [DEMO](docs/DEMO.md#데모-영상)에 있습니다.

## 30초 안에 볼 것
| 화면 | 문서 | 코드 |
|---|---|---|
| [현황판](docs/screenshots/desktop/02-dashboard.png) | [AS_IS — 문제 13개와 지표](docs/business/AS_IS.md) | [수집기 디스크 버퍼](src/backend/Mes.Collector/Reliability/DiskBufferSink.cs) + [장애 재현 테스트](tests/Mes.Collector.Tests/ReliabilityTests.cs) |
| [셀 역추적](docs/screenshots/desktop/05-trace.png) | [DECISIONS — ADR 17개](docs/DECISIONS.md) | [레시피 인터록](src/backend/Mes.Domain/Interlock/RecipeInterlock.cs) |
| [현장 단말(WinForms)](docs/screenshots/terminal/station.png) | [MIGRATION — 레거시 SP 전환](docs/MIGRATION.md) | [ERP 아웃박스 디스패처](src/backend/Mes.Application/Integration/OutboxDispatcher.cs) |

CI([.github/workflows/ci.yml](.github/workflows/ci.yml))는 시크릿 없이 네 가지를 돌립니다.
- 백엔드: build·test와 커버리지 기준(Domain·Application 80 %)
- MSSQL 통합 테스트: 실행마다 임시 비밀번호를 만듭니다
- 웹: lint·typecheck·test·build·Playwright
- windows: WinForms 빌드와 단말 화면 캡처 산출물

## 구성
```
가상 설비(Modbus TCP / OPC UA) → 수집기(EAP) → MES 코어(.NET 8) → MSSQL
  ├─ 웹 MES: ASP.NET Core API + SignalR + Next.js
  ├─ 현장 단말: WinForms (MVP)
  └─ 가상 ERP 연동 (아웃박스)
```

## 문서 지도
| 알고 싶은 것 | 문서 |
|---|---|
| 공장·문제·목표·효과 | [business/FACTORY](docs/business/FACTORY.md) · [AS_IS](docs/business/AS_IS.md) · [TO_BE](docs/business/TO_BE.md) · [ROI(가정)](docs/business/ROI.md) · [RESULTS(시뮬레이션)](docs/business/RESULTS.md) |
| 구조와 결정 | [ARCHITECTURE](docs/ARCHITECTURE.md) · [DECISIONS(ADR)](docs/DECISIONS.md) · [DOMAIN](docs/DOMAIN.md) |
| 설비·연동 | [PLC_MAP](docs/PLC_MAP.md) · [PROTOCOLS](docs/PROTOCOLS.md) · [ERP_INTERFACE](docs/ERP_INTERFACE.md) · [API](docs/API.md) |
| 화면 | [WEB](docs/WEB.md) · [TERMINAL](docs/TERMINAL.md) · [TERMINAL_DEPLOYMENT](docs/TERMINAL_DEPLOYMENT.md) |
| 데이터·성능·전환 | [MEASUREMENT_INGEST](docs/perf/MEASUREMENT_INGEST.md) · [TRACE_QUERY](docs/perf/TRACE_QUERY.md) · [PARTITIONING](docs/db/PARTITIONING.md) · [MIGRATION](docs/MIGRATION.md) |
| 운영 | [OBSERVABILITY](docs/ops/OBSERVABILITY.md) · [RUNBOOK](docs/ops/RUNBOOK.md) · [DEMO](docs/DEMO.md) |
| 품질(SPC) | [QUALITY_SPC](docs/QUALITY_SPC.md)(공정능력·정규성·규칙 조합 ARL 실험) |
| 계획(APS) | [APS](docs/APS.md)(충방전기 배정: 규칙 기준선 3종 vs CP-SAT, 30일 시뮬레이션, 제안 전용) |
| 디지털 트윈 | [TWIN](docs/TWIN.md)(3D 라인 배치 three.js, 2D·표 대체, 기존 SignalR 이벤트로 갱신, 렌더 fps 실측) |
| 예지보전 | [PREDICTIVE](docs/PREDICTIVE.md)(고장 전조 주입, 단일 값·EWMA·CUSUM·MEWMA 를 같은 오경보율로 비교, 알람이 아닌 정비 권고, 수집기 하트비트) |
| 인사이트·AI | [AI](docs/AI.md) · [MCP](docs/MCP.md)(조회 전용 MCP 서버: 도구 7개, 읽기 전용 토큰, 근거 검사) |
| 경력 자료 | [PROJECT_SUMMARY](docs/career/PROJECT_SUMMARY.md) · [1페이지 요약(PDF)](docs/career/ONE_PAGER.pdf) · [면접 30문항](docs/career/INTERVIEW_QA.md) · [시연 대본](docs/career/DEMO_SCRIPT.md) · [블로그 초안](docs/blog/README.md) |
| 진행 기록·결과 | [progress](progress.md)(단계별 기록·판단 근거) · [report](report.md)(최종 보고) · [TODO_PROMPT](TODO_PROMPT.md)(다음 작업) |

## 저장소 구조
| 경로 | 설명 |
|---|---|
| src/backend/Mes.Domain | 도메인 모델·업무 규칙 (외부 의존 0) |
| src/backend/Mes.Application | 유스케이스 |
| src/backend/Mes.Infrastructure | EF Core(MSSQL/SQLite), 아웃박스, ERP 클라이언트 |
| src/backend/Mes.Api | ASP.NET Core API + SignalR |
| src/backend/Mes.Collector | 수집기(EAP) |
| src/backend/Mes.Equipment.Simulator | 가상 PLC |
| src/backend/Mes.Erp.Mock | 가상 ERP |
| src/backend/Mes.WinForms / Mes.Terminal.Presentation | 현장 단말(View / Presenter) |
| src/backend/Mes.BusinessCase | ROI 계산 |
| src/web | Next.js 웹 MES |
| docs | 업무 분석, 아키텍처, ADR, 운영, 경력 자료 |
