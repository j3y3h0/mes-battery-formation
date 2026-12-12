# 프로젝트 구조 보고서 — 한눈에 보기

> **개인 프로젝트 / 가상 공장.** 실제 회사·공장·데이터가 아니다. 설비는 가상 PLC, ERP 는 가상 ERP, 이력은 데모 시드(시뮬레이션)다.
> 이 문서는 "어디에 무엇이 있고 어떻게 이어지는가"만 다룬다. 세부 설계는 [ARCHITECTURE.md](ARCHITECTURE.md), 결정 이유는 [DECISIONS.md](DECISIONS.md), 결과 수치는 [report.md](../report.md) §3, 진행 기록은 [progress.md](../progress.md).

## 1. 한 문단 요약

가상 2차전지 **화성(Formation) 공장**의 MES 를 처음부터 다시 만든 저장소다. 출발점은 레거시(WinForms + 저장 프로시저 + 수기 엑셀)의 AS-IS 문제 13개([business/AS_IS.md](business/AS_IS.md))이고, 데이터는 **가상 PLC → 수집기 → .NET 8 MES API → 웹·현장 단말·ERP** 로 흐른다. 41단계 명세로 뼈대(추적·인터록·OEE·SPC·ERP 연동·단말 배포·관측성)를 만들었고, 이어서 포트폴리오 정제(A-1~A-4)와 확장(B-1 공정능력, B-2 APS, B-3 MCP 서버, B-4 예지보전, B-5 디지털 트윈)을 붙였다.

## 2. 전체 그림

```mermaid
flowchart LR
    subgraph Field["설비·현장"]
        plc[가상 PLC<br/>Mes.Equipment.Simulator<br/>Modbus TCP · OPC UA]
        col[수집기<br/>Mes.Collector<br/>디스크 버퍼 · 하트비트]
        term[현장 단말<br/>Mes.WinForms<br/>+ Terminal.Presentation]
    end
    subgraph Core["MES(공장 서버)"]
        api[MES API<br/>Mes.Api]
        app[유스케이스<br/>Mes.Application]
        dom[도메인 규칙<br/>Mes.Domain]
        infra[EF Core · SQL<br/>Mes.Infrastructure]
        aps[APS 솔버<br/>Mes.Aps]
        db[(MSSQL / SQLite)]
    end
    subgraph Users["사용자 화면"]
        web[웹<br/>src/web — Next.js<br/>현황판 · 디지털 트윈 · OEE·SPC]
        mcp[MCP 서버<br/>Mes.Mcp<br/>AI 조회 전용]
    end
    erp[가상 ERP<br/>Mes.Erp.Mock]

    plc <--> col
    col -- HTTPS · 멱등 키 --> api
    term -- REST --> api
    web -- REST + SignalR --> api
    mcp -- REST GET 만 --> api
    api --> app --> dom
    api --> aps --> dom
    infra -. 구현 .-> app
    infra --- db
    api -- 아웃박스 --> erp
```

의존 방향은 **Api → Application → Domain** 하나다. Domain 은 외부 패키지를 참조하지 않고, Infrastructure 가 Application 의 추상화(`IMesDbContext`·`IClock` 등)를 구현한다. 이 방향과 "시간·난수·ID 는 주입" 규칙은 아키텍처 테스트가 빌드마다 검사한다.

## 3. 폴더 지도

```text
mes-battery-formation/
├─ src/backend/            .NET 8 솔루션(Mes.sln)
│  ├─ Mes.Domain/          순수 규칙: 셀·트레이 추적, 레시피 인터록, 그레이딩, OEE, SPC·공정능력, 알람, 재고, 탐지기
│  ├─ Mes.Application/     유스케이스: 작업지시·추적·비가동·알람·SPC·ERP 연동·인사이트·정비 권고·트윈 조회
│  ├─ Mes.Infrastructure/  EF Core(MSSQL·SQLite), 마이그레이션, 저장 프로시저, SqlBulkCopy, 시드·데모
│  ├─ Mes.Api/             ASP.NET Core 최소 API, JWT·권한 표, SignalR, /metrics·헬스
│  ├─ Mes.Contracts/       수집기·단말과 주고받는 DTO(설비 이벤트, 하트비트)
│  ├─ Mes.Collector/       라인 엣지 수집기: 폴링, 시작 허가 중계, 결과 ACK, 디스크 버퍼
│  ├─ Mes.Equipment.*      가상 PLC(Simulator), Modbus 직접 구현(Protocols), OPC UA(격리)
│  ├─ Mes.Terminal.Presentation / Mes.WinForms   현장 단말(MVP — 화면 로직은 순수 라이브러리)
│  ├─ Mes.Erp.Mock/        가상 ERP
│  ├─ Mes.Aps/             충방전기 배정 CP-SAT 솔버(제안 전용)
│  ├─ Mes.Mcp/             MCP 서버(stdio, 조회 도구 6개)
│  └─ Mes.BusinessCase/    AS-IS / TO-BE 효과 시뮬레이션
├─ src/web/                Next.js 15 + React 19: 화면, Vitest 단위, Playwright E2E·데모 녹화
├─ tests/                  프로젝트별 xUnit(아키텍처·도메인·유스케이스·MSSQL·API·수집기·단말 …)
├─ tools/Mes.PerfLab/      성능·실험 명령(적재·역추적·SPC ARL·APS·예지보전)
├─ scripts/                개발 환경, 데모 실행·녹화, 커버리지 검사, 1페이지 PDF
├─ docs/                   설계·업무·운영·성능·경력 문서(아래 §6)
├─ report.md · progress.md 최종 보고서 · 재개용 진행 기록
└─ TODO_PROMPT.md          확장 과제 명세(A·B 모두 끝)
```

### 프로젝트별 규모(실측 — 2026-12-12, `.cs` 줄 수, 마이그레이션·obj 제외)

| 영역 | 프로젝트 | 파일 | 줄 |
|---|---|---:|---:|
| 코어 | Mes.Domain | 34 | 3,369 |
| 코어 | Mes.Application | 37 | 4,119 |
| 코어 | Mes.Infrastructure | 14 | 1,250 |
| 코어 | Mes.Api | 17 | 1,167 |
| 코어 | Mes.Contracts | 3 | 147 |
| 설비·수집 | Mes.Collector | 14 | 1,475 |
| 설비·수집 | Mes.Equipment.Simulator | 11 | 1,552 |
| 설비·수집 | Mes.Equipment.Protocols / OpcUa | 4 / 4 | 526 / 388 |
| 단말 | Mes.Terminal.Presentation / Mes.WinForms | 11 / 6 | 1,010 / 631 |
| 확장 | Mes.Aps / Mes.Mcp | 2 / 6 | 322 / 379 |
| 기타 | Mes.Erp.Mock / Mes.BusinessCase / PerfLab | 2 / 7 / 4 | 326 / 1,178 / 649 |
| 웹 | src/web(app·components·lib / 테스트) | — | 2,277 / 570 |
| 테스트 | tests/ 11개 프로젝트 | 70 | 8,894 |

## 4. 기능 → 코드 → 문서 → 테스트

| 기능(AS-IS) | 핵심 코드 | 문서 | 대표 테스트 |
|---|---|---|---|
| 셀·트레이 추적, 역추적(AS-01) | `Domain/Tracking`, `Application/Tracking` | [DOMAIN](DOMAIN.md), [perf/TRACE_QUERY](perf/TRACE_QUERY.md) | `EndToEndFlowTests` |
| 레시피 인터록·승인(4-eyes) | `Domain/Interlock`, `Domain/MasterData` | [PLC_MAP](PLC_MAP.md), [DECISIONS](DECISIONS.md) | `RecipeInterlockTests`, `RecipeVersioningTests` |
| 설비 수집·데이터 유실 0 | `Mes.Collector/Reliability` | [PROTOCOLS](PROTOCOLS.md), [ops/RUNBOOK](ops/RUNBOOK.md) §1 | `ReliabilityTests` |
| 비가동·OEE(AS-02) | `Domain/Downtime`, `Domain/Performance` | [business/TO_BE](business/TO_BE.md) | `OeeCalculatorTests`, `DowntimeTests` |
| 알람 관리(AS-03) | `Domain/Monitoring` | [business/RESULTS](business/RESULTS.md) | `AlarmManagerTests` |
| SPC·공정능력·홀드 권고(B-1) | `Domain/Quality` | [QUALITY_SPC](QUALITY_SPC.md) | `CapabilityTests`, `SpcArlExperimentTests` |
| ERP 연동(아웃박스·대사) | `Application/Integration` | [ERP_INTERFACE](ERP_INTERFACE.md) | `OutboxTests`, `ErpMockTests` |
| 레거시 이관·병행 가동 | `Application/Migration`, SP | [MIGRATION](MIGRATION.md) | `LegacyMigrationTests`(MSSQL) |
| 현장 단말·배포 링 | `Mes.Terminal.Presentation`, `Application/Terminals` | [TERMINAL](TERMINAL.md), [TERMINAL_DEPLOYMENT](TERMINAL_DEPLOYMENT.md) | `StationPresenterTests`, `TerminalUpdatePolicyTests` |
| 관측성·런북 | `Mes.Api/Observability`, `Application/Monitoring` | [ops/OBSERVABILITY](ops/OBSERVABILITY.md) | `OpsMetricsTests` |
| 규칙·통계 인사이트 | `Application/Insights` | [AI](AI.md) | `InsightAnalyticsTests` |
| 충방전기 배정 제안(B-2) | `Mes.Aps`, `Application/Planning` | [APS](APS.md) | `CpSatSchedulerTests`, `ApsServiceTests` |
| AI 조회용 MCP 서버(B-3) | `Mes.Mcp`, `Api/Security/ReadScope.cs` | [MCP](MCP.md) | `McpServerTests` |
| 예지보전·수집기 하트비트(B-4) | `Domain/Maintenance`, `Simulator/Model/Degradation.cs`, `Application/Maintenance` | [PREDICTIVE](PREDICTIVE.md) | `PredictiveTests`, `PredictiveMaintenanceTests` |
| 디지털 트윈(B-5) | `src/web/lib/twin.ts`, `components/Twin3D.tsx`, `Application/Shopfloor/TwinService.cs` | [TWIN](TWIN.md) | `twin.test.ts`, `TwinServiceTests`, E2E |

## 5. 품질을 지키는 장치

- **아키텍처 테스트**: 의존 방향, 결정적 소스(시간·난수·ID 주입), 순수 라이브러리의 UI 참조 금지, OPC UA 스택 격리, MCP 의 GET 전용, 문서 링크·런북 테스트 이름 실재.
- **테스트 층**: 도메인 순수 함수 → SQLite 통합 → MSSQL 통합(Category=MsSql) → API(TestServer) → 웹 Vitest → Playwright E2E(데스크톱·태블릿 캡처) → windows 잡(WinForms 캡처).
- **수치**(원 문서 [report.md](../report.md) §3): .NET 테스트 603개 통과, 라인 커버리지 Domain 91.2 %·Application 97.6 %(실측), 웹 Vitest / Playwright E2E 33 / 17. CI(GitHub Actions) 4개 잡 — 백엔드·MSSQL·웹·windows, 시크릿 없음.
- **숫자 출처 표시**: 문서의 수치는 실측·가정·시뮬레이션 중 무엇인지 붙이고, 재지 않은 것은 "미측정".

## 6. 문서 읽는 순서

| 목적 | 순서 |
|---|---|
| 5분 안에 파악 | [README](../README.md) → 이 문서 → [career/ONE_PAGER](career/ONE_PAGER.md) |
| 업무 문제와 효과 | [business/FACTORY](business/FACTORY.md) → [AS_IS](business/AS_IS.md) → [TO_BE](business/TO_BE.md) → [RESULTS](business/RESULTS.md) |
| 설계 | [ARCHITECTURE](ARCHITECTURE.md) → [DOMAIN](DOMAIN.md) → [DECISIONS](DECISIONS.md) → [API](API.md) |
| 설비·현장 | [PLC_MAP](PLC_MAP.md) → [PROTOCOLS](PROTOCOLS.md) → [TERMINAL](TERMINAL.md) |
| 운영 | [ops/OBSERVABILITY](ops/OBSERVABILITY.md) → [ops/RUNBOOK](ops/RUNBOOK.md) → [DEMO](DEMO.md) |
| 확장(B) | [QUALITY_SPC](QUALITY_SPC.md) → [APS](APS.md) → [MCP](MCP.md) → [PREDICTIVE](PREDICTIVE.md) → [TWIN](TWIN.md) |
| 결과·한계 | [report.md](../report.md)(§3 수치, §4 못 한 일, §5 후속 제안, §6 사람이 할 일) |

## 7. 실행해 보기

```bash
scripts/demo.sh
```

가상 PLC → 수집기 → MES API(데모 이력 + 라이브 투입분) → 웹을 한 번에 띄운다(자세한 옵션·docker compose 는 [DEMO.md](DEMO.md)). 테스트는 `dotnet test Mes.sln`(MSSQL 테스트는 `MES_MSSQL_CONNECTION` 환경변수가 있을 때), 웹은 `src/web` 에서 `npm test`·`npm run e2e`.
