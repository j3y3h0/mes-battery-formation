# 웹 화면 (29단계)

> 개인 프로젝트 / 가상 공장. 화면의 데이터는 데모 시나리오(`DemoScenario`, 시뮬레이션)다.

`src/web` — Next.js 15(App Router) + React 19 + TypeScript. 브라우저에서 API(`NEXT_PUBLIC_MES_API`, 기본 `http://localhost:5000`)를 직접 부르고, 현황판은 SignalR 로 실시간 갱신한다.

## 실행
```bash
Mes__Demo__Seed=true dotnet run --project src/backend/Mes.Api -- --urls http://localhost:5000
```
```bash
cd src/web && npm ci && npm run dev
```
`http://localhost:3000` → 데모 계정 선택.

## 화면
(29단계 10개 + 31단계 단말 배포 1개)
| 경로 | 화면 | 대응 AS-IS | 핵심 |
|---|---|---|---|
| `/` | 현황판 | AS-01 | KPI 타일 5개 + 설비 카드(상태 = 아이콘+글자+색), SignalR 갱신, 재연결 시 전체 재조회, 1분 안전망 |
| `/equipment` | 설비 | — | 기준정보 + 상태, 이상 사이클 시간 변경(사유 필수) |
| `/work-orders` | 작업지시 | AS-01 | 서버가 준 `allowedActions` 만 버튼으로(상태 머신은 도메인) |
| `/trace` | 역추적 | AS-04 | 셀 → 공정·설비·레시피·트레이, 트레이 동료 → 정방향 추적 |
| `/performance` | OEE·SPC·파레토 | AS-06 | OEE 막대(목표 85%), X̄ 관리도(이탈 점), 홀드 권고 승인/기각, 비가동 파레토 + 누적 표 |
| `/alarms` | 알람 | AS-03 | 근본 원인 + 연쇄 묶음 수, 확인·조치 기록 |
| `/downtime` | 비가동 | AS-02 | 사유 입력 대기, 기한 지남 강조, 표준 코드 선택 |
| `/recipes` | 레시피 승인 | AS-05 | 현재 승인본 대비 파라미터 차이, 작성자 본인 승인 버튼 비활성(서버도 거절) |
| `/audit` | 감사 | AS-11 | 사용자·대상 검색, 전/후 값(마우스 오버) |
| `/erp` | ERP 모니터 | AS-07 | 아웃박스 상태·막힘 원인, 재처리/해결(사유), 재고 대사 |
| `/terminals` | 단말 배포(31단계) | AS-08 | 구버전 단말 비율, 단말별 버전·판정·체크인, 단계 배포·최소 버전·회수 |

메뉴는 `/auth/me` 권한 목록(서버의 역할-권한 표)으로만 거른다. 화면 판단은 보조이고 최종 판단은 서버다.

## 차트 원칙
- 단일 계열 차트는 색 하나(`--series-1`). 상태색(good/warning/serious/critical)은 상태 전용이고, 항상 아이콘·글자와 함께 쓴다.
- 이중 축은 쓰지 않는다. 파레토의 누적 비율은 꺾은선 대신 표로 보여 준다.
- 차트마다 같은 데이터의 표를 함께 둔다(접근성용 표 보기). 호버하면 툴팁이 뜬다.
- 관리한계선은 실선이고 오른쪽 끝에 이름을 붙인다. 이탈 점은 위험색으로 더 크게 그리고, 규칙 이름은 툴팁과 홀드 권고 표에서 보여 준다.

## 태블릿
1024px 미만에서는 메뉴가 상단 가로 막대로 바뀌고, 버튼·입력의 최소 높이가 44px(터치)로 커진다. 캡처한 기기는 Galaxy Tab S4 가로(1138px)라 데스크톱 배치가 유지된다. 세로 태블릿 확인은 report 후속 과제다.

## 테스트
- `npm test`(Vitest 33개): 포맷(KST·TimeSpan), 상태 표시, 메뉴 권한, 차트 계산(눈금·척도·SPC 범위·파레토 누적), 실시간 반영 리듀서(불변성), 디지털 트윈 배치·이동 감지·프레임 통계·적응형 해상도, UI 조각·차트 렌더, API 클라이언트의 ProblemDetails 해석.
- `npm run e2e`(Playwright 17개): 실제 API(데모 시드, 임시 SQLite)와 `next start` 를 띄운다. 화면 10개와 디지털 트윈(3D·2D·표, 렌더 fps 측정 — [TWIN.md](TWIN.md))을 데스크톱·태블릿에서 확인하고, 업무 흐름 5개(권한별 메뉴, 비가동 사유 입력, 레시피 승인, **SignalR 실시간 반영**, 역추적 → 정방향 추적, 작업지시 완료 → 아웃박스)를 돈다. 먼저 `npm run build` 를 해야 한다.
- 캡처: `CAPTURE=1 npm run e2e` → `docs/screenshots/{desktop,tablet}/*.png`.

![현황판](screenshots/desktop/02-dashboard.png)
![OEE·SPC·파레토](screenshots/desktop/03-performance.png)
