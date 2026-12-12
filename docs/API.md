# MES API (28단계)

> 개인 프로젝트 / 가상 공장. 실제 회사 시스템이 아니다.

`src/backend/Mes.Api` — ASP.NET Core 8 최소 API. 실행 후 `/swagger` 에서 전체 목록(OpenAPI)을 본다.

## 실행
```bash
dotnet run --project src/backend/Mes.Api -- --urls http://localhost:5000
```
기본은 SQLite 파일(`mes-demo.db`, 현재 폴더). MSSQL: `Mes__Database__Provider=SqlServer` + 환경변수 `MES_DB_CONNECTION`(연결 문자열은 커밋 금지).
ERP 연동: `Mes__Erp__BaseUrl=http://localhost:5080/` 이면 주기 작업(오더 동기화 30초, 아웃박스 5초, 재고 대사 매일 KST 07:30)이 뜬다.

## 인증·권한
| 항목 | 내용 |
|---|---|
| 방식 | JWT Bearer(HMAC). 서명 키 `Mes__Auth__SigningKey`(32바이트 이상, 환경변수). 없으면 프로세스마다 임시 키(데모 전용) |
| 로그인 | 데모: `POST /api/v1/auth/token {"userId":"op.park"}` — 역할별 개인 계정(공용 계정 없음, AS-11). `"readOnly":true` 면 읽기 전용 토큰(scope=mes.read): 역할과 상관없이 GET·HEAD·OPTIONS 외 요청은 403 `read_only_token` — MCP 서버 같은 자동화 도구용(docs/MCP.md). 운영은 `Mes__Auth__DemoLogin=false` + 사내 IdP(OIDC) 전제 |
| 기본 정책 | 모든 경로 인증 필수. 예외: 토큰 발급, 데모 계정 목록, 데모 모드(`GET /api/v1/demo/mode`), `/health/*`, `/swagger` |
| 읽기 전용 데모 | `Mes__Demo__ReadOnly=true`(기본 false): 사람의 POST·PUT·PATCH·DELETE 를 모두 403 `demo_read_only` 로 거절. 통과: 로그인, SignalR, 수집기 서비스 계정. 엔드포인트 표시가 아니라 HTTP 메서드로 막아 새 쓰기 경로도 빠지지 않음 — `DemoReadOnlyTests` 가 쓰기 엔드포인트 전부를 호출해 확인 |
| 권한 | 엔드포인트 정책 `perm:{Permission}` 을 **역할-권한 표(RolePermissions)에서 생성** → 도메인·API·웹 메뉴가 같은 정의. 서비스 안 `User.Ensure` 가 두 번째 겹(단말 등 다른 진입점도 같은 규칙) |
| 수집기 | 서비스 계정 `svc.collector`(claim `scope=equipment`)만 `api/v1/equipment/*` 호출 가능. 사람 계정은 설비 경로 불가, 서비스 계정은 화면 API 불가 |
| SignalR | `/hubs/shopfloor`, 토큰은 쿼리 `access_token`(허브 경로만 허용) |
| 토큰 만료 | 12시간(한 교대 + 여유). 만료 검사도 `IClock` 기준 |

데모 계정: `op.park`(작업자) `sv.choi`(반장) `qa.lee`·`qa.jung`(품질) `maint.kim`(설비) `admin.it`(IT) `svc.collector`(수집기).

## 오류 = ProblemDetails(RFC 7807)
| 상태 | `code` | 언제 | 수집기 처리 |
|---|---|---|---|
| 400 | `bad_request` | 형식 오류 | 실패 큐 |
| 401 | — | 토큰 없음·만료 | 실패 큐(설정 오류) |
| 403 | `forbidden` | 권한 없음(정책 또는 서비스) | 실패 큐 |
| 403 | `demo_read_only` | 읽기 전용 공개 데모에서 쓰기 요청 | (수집기는 해당 없음) |
| 404 | `not_found` | 없는 대상 | 시작 허가면 **거부** |
| 409 | `concurrency`·`conflict` | 동시 수정(RowVersion)·중복 | 시작 허가면 **거부** |
| 422 | 도메인 코드 | 업무 규칙 위반 | 시작 허가면 **거부** |
| 503 | `erp_unavailable` | ERP 미설정·장애 | — |
| 500 | `internal` | 그 밖(상세 숨김, `traceId`) | 재시도 |

`type = https://mes-formation.local/errors/{code}`, 확장 필드 `code`, `traceId`.

## 실시간 이벤트(SignalR, 서버 → 클라이언트)
| 이벤트 | 내용 |
|---|---|
| `equipmentStatusChanged` | `{equipmentId, state, since}` |
| `alarmRaised` | `{alarmId, equipmentId, code, severity, description, at}` |
| `productionUpdated` | `{equipmentId, total, good, at}` |
| `downtimeReasonRequested` | `{downtimeId, equipmentId, dueAt}` |

현황판 첫 로드·재연결은 `GET /api/v1/dashboard`(설비별 상태·알람·사유 미입력 + WIP·홀드·ERP 미전송 건수를 한 번에).

## 경로 묶음
`/api/v1/` 아래: `dashboard`, `twin`(디지털 트윈: 현황판 설비 상태 + 트레이 위치, docs/TWIN.md), `work-orders`, `trays`·`cells`·`trace/forward`, `alarms`, `downtime`, `oee`, `spc`(공정능력 `spc/charts/{code}/capability` — docs/QUALITY_SPC.md), `aps/proposal`(충방전기 배정 **제안만**, 상태 변경 없음 — docs/APS.md), `maintenance/advice`(?from&to, 기본 최근 14일·최대 31일, 정비 권고 — 알람 아님·저장 안 함, docs/PREDICTIVE.md), `equipment`·`reason-codes`·`recipes`, `inventory/stock`, `reports/daily`, `audit`, `erp/outbox`·`erp/reconciliation`, `stations/{equipmentId}`(+`/track-in`·`/track-out`, 현장 단말 30단계 — docs/TERMINAL.md), `terminals`(버전 확인 `GET /terminals/version` 은 익명 — 로그인 전 최소 버전 강제, 체크인·설정·배포 관리 — docs/TERMINAL_DEPLOYMENT.md). 설비 수집: `api/v1/equipment/{events,start-permit,measurements,collector-heartbeat}`(Mes.Contracts `EquipmentRoutes`, 하트비트는 30 s 마다·204). 운영: `ops/metrics`·`ops/health`·`ops/collectors`(ViewDashboard) + 루트 `/metrics`(Prometheus), `/health/live`·`/health/ready`(익명, ready = DB 만) — docs/ops/OBSERVABILITY.md. 인사이트(36단계, 규칙·통계, 조회 전용): `insights/defects`·`insights/downtime`(?from&to, 기본 최근 24h, 최대 31일)·`insights/daily`(?day, `daily.md` 는 마크다운) — docs/AI.md.

## 테스트
`tests/Mes.Api.Tests` — WebApplicationFactory + 임시 SQLite + 고정 시계: 401/403/404/422/503 ProblemDetails, OpenAPI 문서, 데모 로그인 on/off, 토큰 만료, **실제 수집기 `HttpMesGateway` 호환**(시작 거부 변환·멱등), SignalR 푸시·무토큰 거부, 작업지시→트레이 투입→시작 허가→추적·감사 흐름, ERP 운영 API 권한, 주기 작업 등록. `TerminalClientTests`: 단말의 실제 `HttpTerminalApi`·Presenter 왕복. `ObservabilityTests`: 헬스 인증 경계, 수집 지연 → 지표·Prometheus 텍스트, 경로 템플릿 라벨.
