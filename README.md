# 2차전지 화성(Formation) 공장 MES 현대화

```bash
scripts/demo.sh            # 가상 PLC → 수집기 → MES API → 웹 (.NET 8 SDK + Node 20+, 옵션: --seed 34 --speed 60 --no-web)
```
웹 http://localhost:3000 에 `sv.choi`(반장)·`op.park`(작업자)·`qa.lee`(품질)·`admin.it`(관리자)로 로그인, API http://localhost:5000/swagger.
Docker 만 있으면 `docker compose up --build`. 자세히: [docs/DEMO.md](docs/DEMO.md)

> **가상 공장 시뮬레이션.** 실제 회사·실제 데이터가 아니고 모든 수치는 측정값·가정값·시뮬레이션 값 중 무엇인지 출처를 표시한다.

[![CI](https://github.com/j3y3h0/mes-battery-formation/actions/workflows/ci.yml/badge.svg)](https://github.com/j3y3h0/mes-battery-formation/actions/workflows/ci.yml)
CI([.github/workflows/ci.yml](.github/workflows/ci.yml), 시크릿 없음): 백엔드 build/test + 커버리지 기준(Domain·Application 80 %) · MSSQL 통합 테스트(실행마다 임시 비밀번호) · 웹 lint/typecheck/test/build/Playwright · windows 에서 WinForms 빌드 + 단말 화면 캡처 산출물.

(초안 — 단계별로 채워 나간다. 진행 상황은 [progress.md](progress.md))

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
| 인사이트·AI | [AI](docs/AI.md) |
| 다음 작업(에이전트 지시서) | [TODO_PROMPT](TODO_PROMPT.md) |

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
