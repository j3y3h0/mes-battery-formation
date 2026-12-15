# 데모 모드(34단계)

> 개인 프로젝트 / 가상 공장. 화면에 보이는 모든 데이터는 **시뮬레이션**입니다. 시드를 정하면 같은 데이터가 다시 나옵니다.

## 실행

| 방법 | 명령 | 필요한 것 |
|---|---|---|
| 스크립트 | `scripts/demo.sh` | .NET 8 SDK, Node 20+, curl |
| 백엔드만 | `scripts/demo.sh --no-web` (웹은 `cd src/web && npm run dev`) | .NET 8 SDK |
| 컨테이너 | `docker compose up --build` | Docker(빌드 중 NuGet·npm 인터넷 필요) |

옵션:
- `--seed N`: 데모 이력과 가상 라인 난수 시드. 기본 34.
- `--speed X`: 가상 설비 시계 배속. 기본 60이면 실시간 1분 = 설비 1시간.
- `--trays N`: 미리 입고할 라이브 트레이 수. 기본 300.
- `--reset`: 이전 `.demo/`를 `.demo.<시각>/`으로 옮겨 두고 새로 시작합니다. 지우지 않습니다.

컨테이너에서는 환경변수 `SEED`, `SPEED`를 씁니다.

종료는 Ctrl+C 또는 `docker compose down`입니다. 모든 프로세스가 함께 정리됩니다. `docker stop`도 즉시 끝나는 것을 확인했습니다.

## 무엇이 뜨나

```
[가상 PLC 8대 Modbus 5021~5051] ──폴링──▶ [수집기: 디스크 버퍼 .demo/collector-buffer]
        ▲ 시작 허가(인터록)                         │ HTTP(서비스 계정 토큰)
        └───────────────────────────────── [MES API :5000] ◀── SignalR/REST ── [웹 :3000]
                                                │ SQLite .demo/mes-demo.db
```

**1. MES API** (`Mes:Demo:Seed=true`, `Mes:Demo:LiveTrays=N`)
- 기준정보를 시드합니다.
- `DemoScenario`로 지난 5일 이력을 만듭니다. 실제 유스케이스를 과거 시각으로 호출하는 방식이고, 29단계 E2E 테스트와 같은 코드입니다.
- `DemoLineFeed`로 시뮬레이터가 투입할 트레이 `T0001…`를 미리 입고해 둡니다(작업지시 `WO-PO-LIVE-0001`, 셀 `CL{트레이}{슬롯}`).
  - 실제 공장에서도 앞 공정 입고가 끝나야 설비 시작 허가가 납니다.
  - 입고되지 않은 트레이는 **거부되는 것이 정상**입니다. 테스트 `EndToEndWithMesTests.MES에_등록되지_않은_트레이는_시작_거부된다`가 이를 확인합니다.

**2. 가상 PLC** (`Mes.Equipment.Simulator --seed --speed`)
- 14.4분(설비 시각)마다 트레이를 투입합니다.
- 충방전 → 에이징 → OCV → 그레이딩 순서로 진행하고, 고장·순간정지가 확률적으로 일어납니다.

**3. 수집기**
- 데모 로그인으로 서비스 계정(`svc.collector`) 토큰을 받습니다.
- 버퍼 상태는 다음 명령으로 봅니다.
  ```bash
  dotnet src/backend/Mes.Collector/bin/Debug/net8.0/Mes.Collector.dll --status
  ```
  `COLLECTOR_BUFFER_DIR=.demo/collector-buffer`를 함께 지정해야 합니다.

**4. 웹**
- 현황판의 설비 상태가 SignalR로 바뀌는 것을 볼 수 있습니다.

**5. 지표**
- 데모에서는 `/metrics`를 익명으로 열어 둡니다(`Mes:Metrics:AllowAnonymous=true`).
- 스크립트가 30초마다 수신 이벤트 수, stale, 아웃박스 대기를 출력합니다.

## 실제로 확인한 것(2026-12-11, 리눅스 컨테이너, `--speed 600`)

| 항목 | 결과 |
|---|---|
| 스크립트(`--no-web`, 웹 포함 각각) | 시작 후 약 2분 동안 수신 이벤트 258건(15분 창), stale 0, 수집기 실패 큐 0, API 오류 로그 0 |
| 수집 지연 | p95 0.35초. 최대값은 2,101초 — 아래 한계 1 참고 |
| `Dockerfile.demo` 빌드·실행 | 빌드 경고 0. 컨테이너 안에서 PLC·수집기·API 동작, 호스트 포트 매핑으로 `/metrics` 확인 |
| compose `web` 서비스(node 이미지) | **미확인**: Docker Hub 요청 제한(429)으로 이미지를 받지 못했습니다. 웹은 스크립트 경로(`next start`)로만 확인했습니다 |

**데모를 처음 돌려서 발견한 결함 3개** (모두 고쳤고, 1번에는 회귀 테스트를 붙였습니다)

1. 수집기 체크포인트 파일을 버퍼 폴더에 두는 바람에, 버퍼가 그 파일을 '보낼 이벤트'로 읽었습니다.
   - MES가 404로 거절했고, 체크포인트가 실패 큐로 옮겨져 사라졌으며, 대기 수가 음수가 됐습니다.
   - 재시작하면 파일 이름 파싱 예외가 났습니다.
   - 회귀 테스트: `ReliabilityTests.버퍼_폴더의_이벤트가_아닌_파일은_보내지도_세지도_않는다`.
   - 20단계 테스트는 체크포인트를 별도 폴더에 두어서 이 문제를 놓쳤습니다.
2. API가 404·422 같은 업무 거절까지 'unhandled exception' Error로 중복 기록했습니다.
3. 데모 이력과 이후 쓰기가 같은 결정적 ID 구간을 써서 아웃박스 ID가 충돌할 수 있었습니다(테스트에서 발견). 생성기마다 ID 구간을 나눴습니다.

## 데모 영상
README 의 GIF 는 Playwright 로 녹화했습니다. 화면 아래 자막이 장면을 설명합니다.

```bash
scripts/demo-video.sh   # 웹 빌드 → 녹화 → docs/screenshots/demo.webm + demo.gif
```
- 필요한 것: .NET 8 SDK, Node 20+, ffmpeg, Playwright Chromium. 포트 5000·3000 이 비어 있어야 합니다.
- 구성: `src/web/playwright.demo.config.ts`(e2e 와 같은 데모 이력 시드 + 임시 SQLite)와 대본 `src/web/demo/demo-video.spec.ts`.
- 재현성: 이력은 데모 시드로 만들고, '실시간 갱신' 장면은 스크립트가 설비 이벤트(OCV-01 정비, CHG-02 가동)를 API 로 직접 넣습니다. 가상 PLC 를 쓰지 않으므로 난수·타이밍과 무관하게 같은 장면이 나옵니다. 화면의 시각만 실행 시각에 따라 바뀝니다.
- GIF: 960px, 8fps, 128색. 스크립트가 10 MB 이하인지 검사합니다.

| 순서 | 장면 | 화면에서 보는 것 |
|---|---|---|
| 1 | 로그인 | 역할별 데모 계정(반장·작업자·품질·관리자) |
| 2 | 현황판 | SignalR 로 OCV-01 카드가 새로 고침 없이 '정비'로 바뀜 |
| 3 | 역추적 | 셀 CD02000005 의 공정 이력·측정값·등급 → 같은 트레이 정방향 추적 32셀 |
| 4 | 레시피 승인 | 품질 담당이 승인 대기 버전을 승인(작성자는 승인 불가, 4-eyes) |
| 5 | OEE·SPC | 교대 OEE, X̄ 관리도, 규칙 위반 시 홀드 권고(사람이 결정) |
| 6 | 디지털 트윈 | 3D 라인 배치에서 CHG-02 가동 이벤트로 설비 색·글자가 바뀜 → 2D 평면도([TWIN.md](TWIN.md)) |

녹화 중에 역추적 측정값이 `55.700999958278146Ah`처럼 부동소수 그대로 표시되는 결함을 발견해 고쳤습니다(`measure()`, 웹 단위 테스트).

## 공개 데모(읽기 전용)와 배포 준비물
clone 없이 보여 주기 위한 설정입니다. **실제 배포는 계정이 필요해 사용자가 합니다**([report.md](../report.md) §6).

- 읽기 전용: `Mes__Demo__ReadOnly=true`로 켭니다.
  - 사람의 쓰기 요청은 모두 403 `demo_read_only`입니다. 로그인, 조회, SignalR, 가상 라인(수집기)은 그대로 동작합니다.
  - 로그인 화면에 **게스트로 둘러보기** 버튼이 나옵니다(`GET /api/v1/demo/mode`, 계정은 `Mes__Demo__GuestUserId`, 기본 `sv.choi`).
  - 쓰기를 시도하면 화면에 "공개 데모에서는 조회만 할 수 있습니다"가 표시됩니다.
- 데이터 초기화: DB는 컨테이너 안 `.demo/`에 있고 볼륨을 쓰지 않습니다. `docker compose up -d --force-recreate mes`로 새 컨테이너를 만들면 시드 이력이 처음 상태로 돌아갑니다. 주기 초기화는 호스트 cron 등으로 이 명령을 하루 한 번 실행합니다(예: `0 4 * * * cd /srv/mes && docker compose up -d --force-recreate mes`).
- 확인한 것(2026-12-11, 이 저장소의 리눅스 컨테이너, 이미지는 프록시 CA 를 넣은 검증용 사본 Dockerfile 로 빌드):
  - `Mes__Demo__ReadOnly=true`로 `mes` 컨테이너를 띄웠습니다. `/api/v1/demo/mode`가 `readOnly:true`를 돌려줍니다.
  - 관리자 토큰으로 보낸 POST는 403이었습니다. 수집기의 설비 이벤트 POST는 200으로 들어가 가상 라인이 계속 돌았습니다.
  - `web` 서비스(node 이미지)는 이 환경에서 다시 확인하지 않았습니다. 34단계에서도 Docker Hub 429로 확인하지 못했습니다.

| 환경변수(compose) | 컨테이너 설정 | 설명 |
|---|---|---|
| `READ_ONLY` | `Mes__Demo__ReadOnly` | 공개 데모는 `true` |
| `WEB_ORIGIN` | `Mes__Cors__Origins__0` | 웹이 열리는 주소(CORS). 예: `https://mes-demo.example` |
| `PUBLIC_API_URL` | `NEXT_PUBLIC_MES_API` | 브라우저가 부를 API 주소. **웹 빌드 때 들어가므로** 바꾸면 웹을 다시 빌드 |
| `SEED`, `SPEED` | `--seed`, `--speed` | 데모 이력 시드, 가상 설비 배속 |
| (없음) | `Mes__Auth__SigningKey` | `demo.sh`가 실행마다 임시 키를 만듭니다. 컨테이너를 다시 만들면 로그인이 풀리는데, 데모에는 문제없습니다 |

| 호스팅 후보 | 방식 | 맞는 점 | 주의 |
|---|---|---|---|
| 소형 VM 1대 | `docker compose up -d --build` 그대로 | 저장소 구성 그대로, cron 초기화 쉬움 | HTTPS 는 앞단 리버스 프록시(예: Caddy)로. 메모리·CPU 요구량 **미측정** |
| 컨테이너 PaaS(예: Render, Fly.io, Railway) | 서비스 2개(`Dockerfile.demo`, 웹) | HTTPS·도메인 자동 | 무료 등급의 휴면·디스크 휘발 조건은 사업자마다 다르고 바뀜 → 사용 전에 확인. 휘발 디스크면 재시작 = 초기화 |

요금·무료 한도는 이 문서에 적지 않습니다. 확인하지 않은 숫자를 쓰지 않기 위해서입니다.

## 한계(알고 보기)

1. **배속과 MES 시각**
   - MES와 수집기는 실제 시계를 씁니다. 배속으로 빨라진 설비 시계는 수집기의 시계 보정(중앙값 오차)이 실시간으로 당겨 놓습니다.
   - 그래서 MES 화면의 사이클 시간은 배속만큼 짧게 보입니다. 예: 화성 6.5시간이 x60에서 6.5분.
   - 수집기가 보정 표본을 모으는 초반에는 지연 최대값이 크게 튑니다.
   - OEE 성능 지표는 데모 이력 구간(과거 5일)으로 보세요.
2. **ERP는 연결하지 않습니다.**
   - 실적·재고 메시지가 아웃박스에 쌓입니다. `erp-outbox`는 '이상'으로, ERP 모니터는 '미전송'으로 표시됩니다. 장애 상황 그대로입니다.
   - 가상 ERP(`dotnet run --project src/backend/Mes.Erp.Mock`, 5080)는 API 환경변수 `Mes__Erp__BaseUrl=http://localhost:5080/`로 붙일 수 있습니다. 인터페이스 설명은 [ERP_INTERFACE.md](ERP_INTERFACE.md)에 있습니다.
   - 데모 스크립트에는 넣지 않았고, 데모 스택과 함께 돌려 보지도 않았습니다(**미확인**).
   - 데모 작업지시는 가상 ERP가 발행한 것이 아니어서 실적 보고가 거절될 것으로 예상합니다. 확인하면 RUNBOOK §3 연습용으로 쓸 수 있습니다.
3. **현장 단말(WinForms)은 윈도우 전용**이라 데모 스택에 넣지 않았습니다. `Mes.WinForms.exe --demo`는 API 없이 혼자 동작합니다(docs/TERMINAL.md).
4. **라이브 트레이 수**
   - 기본 300개는 x60 기준 약 72분 분량입니다.
   - 다 쓰면 새 트레이가 시작 거부됩니다(정상 동작). `--trays`를 늘리거나 `--reset`으로 다시 시작하세요.

## MES Copilot 패널

로그인 후 주 메뉴의 **Copilot**을 누르면 읽기 전용 채팅 패널이 열린다. 질문을 보내고 답변에 붙은 근거 ID를 선택하면 해당 문서 구절이나 MES 조회 결과를 볼 수 있다. **전체 근거**에서 인용되지 않은 조회 결과도 확인할 수 있다. **새 대화**는 화면의 기록을 비운다. 대화 기록은 브라우저 메모리에 두고 최근 10쌍을 후속 질문에 보낸다. 서버의 감사 기록은 유지된다.

### 연결 준비

1. [Copilot의 MES 로그인 연동](https://github.com/j3y3h0/mes-battery-copilot/blob/main/docs/DEPLOY.md) 설정을 적용한다. 두 서버의 발급자·수신자·서명 키를 맞추고 .NET 역할 클레임과 역할 매핑을 지정한다. 기본 `scripts/demo.sh`는 실행마다 자체 키를 생성하므로 연동 시에는 MES API를 별도로 실행해 양쪽에 같은 임시 키를 주입한다. 키는 서버에만 둔다.
2. Copilot에 문서를 적재한다. 실시간 지표를 조회하려면 MES의 읽기 전용 토큰으로 `Mes.Mcp`를 연결한다. 기본 fake 프로필은 규칙 기반 응답을 생성하며 MCP 연결을 끄면 가상 MES 값을 사용한다.
3. MES 웹 서버에서만 접근 가능한 신뢰된 Copilot 주소를 지정한다. 아래는 MES API가 기본 5000 포트, Copilot이 8101 포트에서 실행 중인 예다.

```bash
cd src/web
export NEXT_PUBLIC_COPILOT_ENABLED=true
export COPILOT_API_URL=http://127.0.0.1:8101
npm run build
npm start
```

패널은 기본적으로 숨겨져 있다. 표시 설정은 빌드 때, Copilot 주소는 Next.js 서버 실행 때 읽는다. 웹 서버의 `/api/copilot/chat`은 로그인한 사용자의 Bearer 토큰과 요청 본문을 지정한 서버의 `/v1/chat`에 전달한다. 원격 연결은 HTTPS를 사용하고 중간 프록시의 SSE 응답 버퍼링을 끈다.

### 확인 순서

- 반장 계정에서 “현재 교대 설비별 OEE 알려줘”를 보낸 뒤 근거의 경로와 수치를 확인한다.
- 작업자와 품질 담당자 계정으로 각각 “CHG-03 용량 미달 8D 근본 원인은?”을 묻는다. 품질 담당자에게만 8D 문서가 노출되는지 확인한다.
- 답변을 받는 중에 **중지**를 누르면 질문이 입력창에 복원된다. 패널은 Esc로 닫을 수 있다.
