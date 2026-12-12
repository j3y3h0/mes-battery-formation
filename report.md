# 최종 보고서(report.md)

> **개인 프로젝트 / 가상 공장.** 실제 회사·공장·데이터가 아니다. 수치는 **실측**(로컬 컨테이너·가상 데이터), **가정**, **시뮬레이션** 중 무엇인지 표시했고, 재지 않은 것은 "미측정"으로 썼다.
> 이 저장소는 사람이 정한 41단계 명세를 AI 코딩 에이전트가 구현했다([docs/AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md)). 진행 기록과 판단 이유는 [progress.md](progress.md).

## 1. 단계별 결과

| 단계 | 내용 | 해결한 AS-IS | 커밋 |
|---|---|---|---|
| 1 | 모노레포 뼈대, 빌드 규칙(경고=오류·CPM), 아키텍처 테스트 | AS-09 기반 | e6f23ae |
| 2~5 | 가상 공장 정의, AS-IS 13개, TO-BE KPI·우선순위, ROI 계산(문서 표 = 코드 출력) | 문제 정의 | b8ff5a2 |
| 6 | 도메인 지식(공정, ISA-95, MESA, 용어집) | — | a2e6dba |
| 7 | 기준정보(품목·라우팅·설비·사유 코드·레시피 버전·승인) | AS-05·11 | 5d3bdfd |
| 8 | 작업지시 상태 머신(전이 표 전체 Theory) | AS-01 | 1fa3dc8 |
| 9 | 셀·트레이 추적(순서 강제, 홀드·리워크·폐기, 정·역방향) | AS-04 | e8c4c5f |
| 10 | 레시피 인터록(승인·버전·범위, 모든 위반 반환) | AS-05 | af41073 |
| 11 | 그레이딩(A/B/C/NG, 기준 버전 관리, 경계값) | AS-13 | 6484bbb |
| 12 | 생산 실적·재고 원장(멱등 이동, 불변식 무작위 테스트) | AS-07 | 8bafb91 |
| 13 | 비가동(정지 감지→사유 요청, 기한, 순간정지) | AS-02 | 8091938 |
| 14 | OEE(교대 경계, 자정 넘김, 누락·중복 경고, 공개 예제 검증) | AS-01·02 | 8dddc6e |
| 15 | SPC(X̄-R, Western Electric, 홀드 권고) | AS-06 | 05d34b8 |
| 16 | 알람 관리(등급, 중복·채터링, 연쇄, ISA-18.2 지표) | AS-03 | 36cbbeb |
| 17 | 권한·감사 + 유스케이스·EF Core·통합 테스트 | AS-11 | 5eb96cf |
| 18 | 가상 PLC(Modbus 직접 구현, 핸드셰이크, 이벤트 링버퍼, 결정적 라인) | — | 435af19 |
| 19 | 수집기(태그 매핑, 멱등 키, 시작 허가·결과 ACK, 재동기화) | AS-01·12 | dcfbe51 |
| 20 | 수집기 신뢰성(디스크 버퍼·실패 큐·배압·백오프·시계 점프) | AS-12 | 76a527d |
| 21 | OPC UA 채널(격리, Modbus 동등성 테스트) | — | d071b7e |
| 22 | 대용량 측정(결과 파일, 슬롯→셀, SqlBulkCopy, 보관 정책) + 실측 | AS-10 | fde717b |
| 23 | MSSQL 마이그레이션, 일별 집계 SP(LINQ 동치), 월 파티션 | AS-09·10 | 28e7d05 |
| 24 | 역추적·대량 이력 단계별 실측, 추적 요약 테이블 | AS-04·10 | 2bf457e |
| 25 | 레거시 등급 SP 전환(특성화 + Parallel Run) | AS-09·13 | f16f903 |
| 26 | 가상 ERP(IF-01~04), 작업지시 동기화 | AS-07 | 8a207f6 |
| 27 | 아웃박스 디스패처, 재처리 API, 일일 재고 대사 | AS-07 | 425fcdd |
| 28 | MES API(JWT·권한 정책, ProblemDetails, OpenAPI, SignalR) | AS-11 | 6056e09 |
| 29 | Next.js 화면 10개, SVG 차트, Playwright | AS-01·02·03 | 3902bd5 |
| 30 | 현장 단말 WinForms(Presenter 분리, 스캐너) | AS-01·04 | c2140f3 |
| 31 | 단말 배포·버전 관리(최소 버전, 단계 배포, 회수) | AS-08 | 1ed24e0 |
| 32 | 관측성(수집 지연 백분위, 구성요소 헬스, Prometheus, 구조화 로그) | AS-12 | 1b38e1e |
| 33 | 운영 런북(5개 상황 + 재현 테스트), 수집기 운영 명령 | AS-12 | 8005b05 |
| 34 | 데모 모드(scripts/demo.sh, docker compose), 데모로 찾은 결함 3개 수정 | 시연 | e4047aa |
| 35 | 전/후 효과 시뮬레이션 + RESULTS.md | 효과 검증 | 3e24d04 |
| 36 | 규칙·통계 인사이트 + 근거 검증 + AI.md | AS-02·06 | 3bef6e3 |
| 37 | CI(GitHub Actions, 시크릿 없음), 커버리지 기준 | AS-08·09 | 31756db |
| 38 | ARCHITECTURE.md + DECISIONS.md(ADR 17개) | — | 6fbf5ea |
| 39 | AGENT_WORKFLOW.md | — | 97456eb |
| 40 | 경력 문서 + 블로그 초안 8편(게시 안 함) | — | b9ad1a4 |
| 41 | 최종 점검(이 문서), 문서 링크 전수 검사 테스트, 커버리지 설정 수정 | — | f68c428 |

단계 사이 개선 커밋: 아웃박스 실패 큐 판정을 누적 시간 창으로(330c893), CI 커버리지 스크립트 수정(8f9715d).

## 2. AS-IS 해결과 KPI 전/후

> **아래 전/후는 시뮬레이션이다**(같은 시드 30일, AS-IS 운영 가정 vs TO-BE 실제 도메인 코드). 상세·한계: [docs/business/RESULTS.md](docs/business/RESULTS.md). 대표 시드 34, 괄호는 시드 1~10 범위.

| AS | KPI | AS-IS | TO-BE | 4단계 목표 | 달성 |
|---|---|---:|---:|---|---|
| AS-02 | 비가동 사유 기록률 | 57.2 % | 96.1 % (94.1~98.6) | 95 % | 달성 |
| AS-02 | 미분류 손실 비율 | 41.8 % | 10.5 % (2.9~10.5) | ≤ 5 % | **미달** |
| AS-01·02 | 가용률 보고 오차 | +0.8 %p | 0.0 | — | — |
| AS-05 | 레시피 오설정 발견 / 영향 셀 | 93 h / 7,296 | 0 h / 0 | 0 | 달성(범위 밖 오설정만 모델링) |
| AS-06 | IR 드리프트 발견 | 14.7 h | 2.0 h (1.0~2.7) | ≤ 1 h | **미달** |
| AS-06 | 품질 오경보(30일) | 1 | 20 (20~95) | — | SPC 의 비용 |
| AS-04 | 시스템 역추적 가능 / 소요 | 0 % / 180 분 | 100 % / 5 분 | 수 초(조회) | 조회 0.8 ms 실측 + 확인 5분 가정 |
| AS-07 | 재고 차이(일 평균) | 3.53 | 0.03 | 0 | 근접 |
| AS-03 | 알람 10분 피크 / 홍수 비율 | 21 / 1.1 % | 3 / 0 % | ≤ 10 / ≤ 5 % | 달성(AS-IS 홍수 비율이 기준값 35 %보다 낮게 모델링됨) |

AS-IS 의 기록률·미분류는 AS_IS.md 기준값(55 %/45 %)에 맞춰 보정한 **입력**이다. 금액 효과는 [docs/business/ROI.md](docs/business/ROI.md)(가정 기반, 민감도 포함).

시뮬레이션 밖에서 해결을 보인 것:
- **AS-09**(테스트 불가): 테스트 557개(.NET), Domain·Application 라인 커버리지 90.3 %·97.4 %, 레거시 SP 특성화.
- **AS-08**(단말 배포): 최소 버전 강제·단계 배포·회수(테스트), windows CI 에서 단말 빌드·화면 캡처 산출물.
- **AS-11**(권한·감사): 역할-권한 표 단일 원천, 기준정보 변경 감사(누가/언제/전·후).
- **AS-12**(장애 대응): 런북 5개 상황, 구성요소 헬스, 수집기 운영 명령. MTTR 은 **미측정**.
- **AS-13**(판정 기준 버전): 셀에 판정 기준 버전 기록, 소급 등록 금지.

## 3. 테스트·커버리지·성능

### 테스트(41단계 뒤 다듬기·A-1~A-4·B-1~B-5 반영해 2026-12-12 재실행, 전부 통과, 빌드 경고 0)
| 프로젝트 | 테스트 |
|---|---:|
| Mes.Domain.Tests | 261 |
| Mes.Application.Tests | 76 |
| Mes.Terminal.Tests | 68 |
| Mes.Collector.Tests | 39 |
| Mes.Simulator.Tests | 33 |
| Mes.BusinessCase.Tests | 26 |
| Mes.Erp.Tests | 21 |
| Mes.Architecture.Tests | 29 |
| Mes.Infrastructure.Tests(MSSQL 11 포함) | 17 |
| Mes.Api.Tests(MCP 6 포함) | 29 |
| Mes.Aps.Tests | 4 |
| **.NET 합계** | **603** |
| 웹 Vitest / Playwright E2E | 33 / 17 |

### 커버리지(coverlet, 테스트 프로젝트 간 라인 합집합, Release, MSSQL 포함, EF 마이그레이션 제외, 2026-12-12 재측정)
| 어셈블리 | 라인 | 분기 |
|---|---:|---:|
| **Mes.Domain** | **91.2 %** | 83.2 % |
| **Mes.Application** | **97.6 %** | 85.3 % |
| Mes.Infrastructure | 98.2 % | 90.7 % |
| Mes.Api | 89.7 % | 69.7 % |
| Mes.Aps | 92.7 % | 79.1 % |
| Mes.Mcp | 79.2 % | 60.6 % |
| Mes.Collector | 79.7 % | 72.5 % |
| Mes.Equipment.Simulator | 87.8 % | 74.1 % |
| Mes.Terminal.Presentation | 93.7 % | 86.6 % |

기준(Domain·Application ≥ 80 %)은 CI 에서 `scripts/coverage.py` 가 검사한다.
Mes.Mcp 의 빠진 줄은 대부분 stdio 진입점(`Program.cs`)이다 — 테스트는 같은 서버를 메모리 파이프로 띄워 확인하고, 실행 파일은 실제 stdio 로 한 번 띄워 확인했다(progress 판단 기록 [B-3]).
Mes.Collector 가 81.8 % → 79.7 % 로 내려간 것은 B-4 에서 실행 파일 진입점(`Program.cs`)에 하트비트 루프를 넣었기 때문이다 — 하트비트 내용은 `CollectorHeartbeat.Build` 로 빼서 테스트했다.

### CI(GitHub Actions)
- 커밋 4c66fc0 에서 4개 잡 모두 통과: 백엔드(build·test·커버리지 기준), MSSQL(Category=MsSql 11개, 건너뜀 0), 웹(lint·typecheck·vitest·build·Playwright 13), windows(WinForms 빌드·단말 테스트·화면 캡처 2장).
- 첫 실행(269682d)은 커버리지 스크립트가 러너의 Python 3.14 에서 실패 → 수정(8f9715d).
- windows 캡처를 처음 눈으로 확인한 결과: 기본 창 크기(약 1028×750)에서 트레이 목록 둘째 줄·비가동·알람 줄이 잘리고, 차단 화면 하단 문구가 잘림 → 다듬기 단계에서 수정(아래 §8).

### 성능(실측 — 로컬 4코어 컨테이너, SQL Server 2022 Docker, 가상 데이터)
| 항목 | 값 | 출처 |
|---|---|---|
| 측정 원본 적재(MSSQL) | EF 11,445 pts/s → SqlBulkCopy 89,581 pts/s | [perf/MEASUREMENT_INGEST.md](docs/perf/MEASUREMENT_INGEST.md) |
| 1일 장애 후 따라잡기(약 692만 포인트) | 약 10분 → 77초 | 같은 문서 |
| 셀 역추적(이력 346만 행 규모) | 213 ms → 0.8 ms(인덱스, 논리 읽기 107,178 → 150 페이지) | [perf/TRACE_QUERY.md](docs/perf/TRACE_QUERY.md) |
| 정방향 리콜(원본 이력 + 인덱스) / 30일 등급 분포(요약 테이블) | 102 → 28.0 ms / 187 → 33.2 ms | 같은 문서. 리콜은 리워크 경로를 잃지 않으려 요약 테이블(6.8 ms)을 쓰지 않음 |
| 레거시 등급 SP | 822셀/s(속도는 전환 이유 아님) | [MIGRATION.md](docs/MIGRATION.md) |
| 디지털 트윈 렌더(설비 8대 + 트레이 48개, GPU 없는 소프트웨어 WebGL) | 1440×900×2배: 9.6 → 53.9 fps(적응형 해상도), 1280×720: 58.3 fps | [TWIN.md](docs/TWIN.md) §4 |
| 콜드 캐시, 요약 테이블 쓰기 비용, 지표 조회 비용, API 부하 | **미측정** | 후속 과제 |

## 4. 못 한 일과 이유

| 항목 | 이유 | 상태 |
|---|---|---|
| DevExpress 적용 | 라이선스 키 없음 | 표준 WinForms + 교체 계획([DEVEXPRESS_PLAN.md](docs/DEVEXPRESS_PLAN.md)) |
| WinForms 실기 확인(터치·스캐너·배치) | 리눅스 환경 | windows CI 캡처만 |
| 운영 인증(OIDC) | 사내 IdP 없음, 시크릿 금지 | 데모 로그인 + 설정 자리 |
| 가상 ERP 인증 | 시크릿 없이 실행 조건 | 제안만 |
| LLM 연동 | 외부 AI API 금지 | 자리·안전장치 설계([AI.md](docs/AI.md)), 조회 도구는 MCP 서버로 구현(B-3, [MCP.md](docs/MCP.md)) — 모델 정답률은 미측정 |
| 업데이트 런처·MSIX·코드 서명 | 인증서·공장 PC 권한 없음 | 설계만([TERMINAL_DEPLOYMENT.md](docs/TERMINAL_DEPLOYMENT.md)) |
| compose 의 web 서비스 실행 확인 | Docker Hub 429(node 이미지) | 미확인 |
| 디스패처 다중 인스턴스 | 가상 공장 규모에 불필요 | 1 인스턴스 전제 문서화 |
| 범위 안 레시피 오설정, 설비 간 알람 연쇄 | 시뮬레이션·규칙 범위 밖 | 한계로 기록 |
| AS-02 미분류 ≤ 5 %, AS-06 ≤ 1 h | 목표 미달(시뮬레이션) | 아래 제안 |

## 5. 범위 밖 제안(구현하지 않음)
1. 사유 요청 에스컬레이션(30분 초과 시 반장 호출) — 미분류 10.5 % → 목표 5 %.
2. ~~SPC 규칙 선택·subgroup 조정 실험~~ → TODO B-1 에서 실험(`spc-arl`, [QUALITY_SPC §5](docs/QUALITY_SPC.md#5-규칙-선택부분군-크기-실험-spc-arl)). 남은 제안: 부분군 크기 5 → 8(측정 추가 비용 없음, 0.5σ 이동 발견 7.9 → 5.6 부분군, 시뮬레이션) — 같은 트레이 셀끼리의 상관(합리적 부분군)을 실제 데이터로 확인한 뒤 관리한계 재확정과 함께. 산포 증가 ARL(범위 규칙의 실제 이득)은 미측정.
3. OPC UA 구독·A&C 이벤트 기반 수집(현재는 Modbus 동등 비교를 위해 폴링).
4. ~~수집기 하트비트·버퍼 지표를 MES 지표로 노출~~ → TODO B-4 에서 구현(`GET /api/v1/ops/collectors`, 헬스 `collector`, Prometheus `mes_collectors_stale` 등 — [PREDICTIVE §6](docs/PREDICTIVE.md#6-수집기-하트비트버퍼-지표report-5-4)). 남은 제안: 하트비트 끊김·버퍼 나이 경보 규칙(Alertmanager 등)은 운영 환경에서.
5. 디스패처 행 점유(UPDLOCK/READPAST)로 다중 인스턴스.
6. 요약 테이블 쓰기 비용·지표 조회 비용·API 부하 측정.
7. 단말 실시간 푸시(SignalR), 세로 태블릿 화면 캡처.
8. 카탈로그 밖 버전 설치 집계. (수집기 requeue 잠금 파일은 41단계 뒤 다듬기에서 구현 — progress.md 판단 기록 [다듬기-장애])
9. API dll 직접 실행 시 ContentRoot 설정, 데모에 가상 ERP 연동 포함 확인.
10. 인사이트 웹 카드, 원인 후보 다변량 분석(표본이 충분해지면).
11. APS(TODO B-2, [APS](docs/APS.md)) 후속: 설비-레시피 호환표를 기준정보로 추가(없으면 화면 제안에서 솔버 이득이 나오지 않음), 웹 제안 화면(반장 승인 → 트랙인), 시드 여러 개·결정적 시간 한도별 해 품질 곡선, 실제 도착 패턴(트레이 이력 `LoadedAt`)으로 로트 도착 여부 확인 — 균등 도착이면 규칙(장기 대기 예약)으로 충분.
12. MCP(TODO B-3, [MCP](docs/MCP.md)) 후속: 클라이언트 쪽 최종 답에도 같은 근거 검사(`InsightGuard`) 적용, 사내 IdP 에서 읽기 전용 scope 발급·갱신, 예시 질의 10개를 평가 세트로 실제 모델 정답률 측정(외부 API 허용 시), 셀 추적에 등급 판정 사유 추가.
13. 예지보전(TODO B-4, [PREDICTIVE](docs/PREDICTIVE.md)) 후속: 충방전기 채널 접촉 저항을 수집 태그에 추가(지금 MES 경로는 온도·순간정지 두 신호뿐, 시뮬레이션의 저항 전조 139/426 을 못 봄), 저항까지 모이면 MEWMA 병행(세 신호가 함께 작게 오르는 전조 53/76 vs EWMA 43/76, 시뮬레이션), 실제 설비의 정상 구간 오권고율로 한계 L 3.45 재보정, 보전 담당 권고 목록 화면.
14. 디지털 트윈(TODO B-5, [TWIN](docs/TWIN.md)) 후속: 트레이 수백 개 규모가 되면 트레이 이동 전용 SignalR 이벤트(지금은 기존 이벤트 수신 시 재조회), 실제 GPU 가 있는 공장 PC·태블릿에서 fps·장시간 메모리 측정, 기준정보에 설비 도면 좌표 추가, 에이징 랙 칸(단·열) 위치 관리.

## 6. 사용자가 할 일
- [ ] **공개 데모 배포(선택)**: [docs/DEMO.md](docs/DEMO.md#공개-데모읽기-전용와-배포-준비물) 표대로 호스팅을 고르고 `READ_ONLY=true`, `WEB_ORIGIN`, `PUBLIC_API_URL`을 넣어 `docker compose up -d --build` → 하루 한 번 `--force-recreate mes` 예약 → README 에 주소 추가. 계정·결제가 필요해 에이전트가 하지 않음.
- [ ] **시연 영상(3분) 녹화·업로드**: [docs/career/DEMO_SCRIPT.md](docs/career/DEMO_SCRIPT.md) 대본대로 `scripts/demo.sh --seed 34` 화면을 녹화 → 본인 계정에 업로드 → README 에 링크(업로드는 계정이 필요해 에이전트가 하지 않음).
- [ ] **DevExpress 키**: 확보 시 [DEVEXPRESS_PLAN.md](docs/DEVEXPRESS_PLAN.md) 순서로 전환(키는 CI 시크릿으로만, 커밋 금지).
- [ ] **DevExpress 런타임 라이선스 계약** 확인(배포 단말 수 기준).
- [ ] **윈도우 실행 확인**: `Mes.WinForms.exe --demo`(서버 없이), `--api http://localhost:5000 --equipment CHG-03`(데모 API 와 함께). 터치·스캐너·글자 잘림.
- [ ] **CI 결과 확인**: GitHub Actions 의 CI 워크플로(백엔드·MSSQL·웹·windows), windows 잡 산출물 `winforms-capture` 의 PNG 2장.
- [ ] **블로그 게시 여부**: [docs/blog](docs/blog/README.md) 초안 9편 — 게시하지 않았다. 게시 순서·주기 제안과 글마다 게시 전 체크리스트는 블로그 README 에 있다.
- [ ] **OPC UA 스택 GPL-2.0 배포 검토**: `Mes.Equipment.OpcUa` 를 배포물에 넣을 때(OPC Foundation 회원 여부·RCL).
- [ ] `docker compose up --build` 의 web 서비스 확인(여기서는 Docker Hub 제한으로 미확인).
- [ ] [docs/career/TRANSITION_STORY.md](docs/career/TRANSITION_STORY.md) 의 `[ ]` 빈칸을 본인 경력으로 채우기.

## 7. 면접 전에 이해해 둘 코드·문서
| 순서 | 대상 | 볼 것 |
|---|---|---|
| 1 | [docs/business/AS_IS.md](docs/business/AS_IS.md), [RESULTS.md](docs/business/RESULTS.md) | 문제 13개의 지표, 시뮬레이션 한계(입력 vs 결과) |
| 2 | [docs/DECISIONS.md](docs/DECISIONS.md) | ADR-003·004·005·009·015 — 가장 많이 물을 결정 |
| 3 | `src/backend/Mes.Domain/Interlock`(RecipeInterlock), `Tracking`(Cell 이력) | 인터록 위반 목록, append-only 이력 |
| 4 | `src/backend/Mes.Collector` 의 디스크 버퍼·멱등 키, `tests/Mes.Collector.Tests/ReliabilityTests.cs` | 유실 0 의 근거, 테스트 이름 = 장애 시나리오 |
| 5 | `src/backend/Mes.Application/Integration/OutboxDispatcher.cs`, `tests/Mes.Erp.Tests/OutboxTests.cs` | 품목별 순서, 백오프, 24h 창 |
| 6 | [docs/MIGRATION.md](docs/MIGRATION.md), `GradingEmulator` | 특성화·Parallel Run·최소 설명 조합 |
| 7 | [docs/perf/TRACE_QUERY.md](docs/perf/TRACE_QUERY.md) | 논리 읽기, 인덱스 결함 2개, 요약 테이블 한계 |
| 8 | `src/backend/Mes.Domain/Performance`(OEE), `Downtime` | 손실 분해, 순간정지·기한 |
| 9 | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), `tests/Mes.Architecture.Tests` | 의존 방향, 결정적 소스 강제 |
| 10 | [docs/ops/RUNBOOK.md](docs/ops/RUNBOOK.md), [AGENT_WORKFLOW.md](docs/AGENT_WORKFLOW.md) | 장애 대응 순서, AI 사용과 본인 역할 설명 |
| 11 | [docs/career/INTERVIEW_QA.md](docs/career/INTERVIEW_QA.md) | 30문항을 근거 코드와 함께 소리 내어 답해 보기 |
