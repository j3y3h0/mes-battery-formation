# 2차전지 화성(Formation) 공장 MES 현대화 — 개인 포트폴리오 프로젝트

```bash
scripts/demo.sh            # 가상 PLC → 수집기 → MES API → 웹 (.NET 8 SDK + Node 20+, 옵션: --seed 34 --speed 60 --no-web)
```
웹 http://localhost:3000 에 `sv.choi`(반장)·`op.park`(작업자)·`qa.lee`(품질)·`admin.it`(관리자)로 로그인, API http://localhost:5000/swagger.
Docker 만 있으면 `docker compose up --build`. 자세히: [docs/DEMO.md](docs/DEMO.md)

> **개인 프로젝트 / 가상 공장.** 실제 회사·실제 데이터가 아니다. 모든 수치는 측정값·가정값·시뮬레이션 값 중 무엇인지 출처를 표시한다.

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
