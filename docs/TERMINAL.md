# 현장 단말 (30단계, WinForms MVP)

> 개인 프로젝트 / 가상 공장. 화면·데이터는 모두 가상이다. 리눅스 개발 환경에서는 **빌드만** 확인했고, 실행·화면 캡처는 windows CI 잡(37단계)에서 한다.

설비 앞 작업자가 쓰는 큰 버튼 화면이다. 웹(29단계)은 관리·분석용이고, 단말은 "스캔 한 번 = 작업 하나"에 맞춘다(ADR-011: 웹+단말 이원화).

## 구성
| 프로젝트 | 대상 | 내용 |
|---|---|---|
| `Mes.Terminal.Presentation` | net8.0 (UI 참조 없음, 아키텍처 테스트로 강제) | `StationPresenter`, `LoginPresenter`, `KeyboardWedgeDecoder`, `BarcodeParser`, `StationViewModelBuilder`, `OperatorMessages`, `HttpTerminalApi`, `DemoTerminalApi` |
| `Mes.WinForms` | net8.0-windows | `StationForm`·`LoginForm`(뷰 구현), `Ui`(컨트롤 생성·색 — DevExpress 교체 지점), `TerminalSettings` |
| `Mes.Application/Shopfloor/StationService` | 서버 | 스테이션 스냅샷, 투입(track-in)·배출(track-out) |

MVP: 뷰(`IStationView`)는 그리기·입력 전달만 한다. 규칙은 Presenter와 서버에 있고, 둘 다 리눅스에서 테스트한다.

## 작업 흐름
1. 사원증 스캔(`U:op.park`) → 토큰 발급. `ScanTray` 권한이 없는 계정(예: 품질)은 단말에 들어오지 못한다.
2. 모드를 고른다: [투입]·[배출] 버튼, F1/F2 키, 또는 모드 바코드 `CMD:IN`·`CMD:OUT`(장갑을 낀 채로 스캔하는 편이 빠르다).
3. 트레이 라벨을 스캔한다. 결과가 28pt 색 패널과 소리로 바로 나온다(성공=초록 ✔, 거절=빨강/주황 + 할 일).
4. 알람은 [확인]을 누른다. 확인자와 시각이 기록된다. 조치 기록은 설비 담당이 웹에서 남긴다.
5. 비가동은 사유 입력 대기 건(기본: 가장 오래된 건)을 고르고 사유 버튼을 한 번 누르면 기록된다(AS-02).

## 설비 유형별 투입·배출 규칙 (서버 `StationService`)
| 설비 | 투입 스캔 | 배출 스캔 | 이유 |
|---|---|---|---|
| 충방전기 | **도착 등록만**. 공정 시작은 설비의 StartPermit(레시피 인터록)으로만 | 화성 완료 뒤에만 가능 | 인터록 우회 경로를 만들지 않는다(AS-05) |
| 에이징 랙 | 공정 시작 | **공정 완료** | PLC가 없는 설비라 단말이 유일한 신호다 |
| OCV/IR | 공정 시작 | 측정 완료 뒤에만 가능 | 측정값은 설비에서 받는다 |
| 그레이더 | 도착 등록 | 판정 뒤에만 가능 | 판정은 설비 사이클 완료 시점에 한 번에 한다 |

모든 유형에서 투입을 막는 경우:
- 다음 공정이 이 설비와 다르면 `station_wrong_operation`.
- 보류 셀이 하나라도 있으면 `tray_on_hold`.
- 이미 끝난 트레이는 `tray_finished`.
- 같은 설비에 다시 투입하면 오류 대신 `ALREADY`를 돌려준다.

배출할 때 트레이가 다른 설비에 있으면 `tray_not_here`. 배출하면 트레이 위치가 `BUFFER`로 바뀐다.

## 스캐너(키보드 웨지)
USB 스캐너는 키보드처럼 글자를 빠르게 치고 끝에 Enter를 보낸다. `KeyboardWedgeDecoder`는 다음 순서로 판정한다.

- 종결 문자는 Enter 또는 Tab이다.
- 키 사이 간격이 모두 50ms 이하면 **스캐너 입력**으로, 하나라도 50ms를 넘으면 **수기 입력**으로 본다.
- 수기 입력은 기본으로 거부한다. AS-IS의 "트레이 번호 오입력"을 막으려는 것이다. 옵션으로 허용할 수 있다.
- 키 사이 간격이 1초를 넘으면 앞 조각을 버린다(끊긴 읽기).
- 4자 미만이나 64자 초과 입력은 거부하고, STX 같은 제어 문자는 무시한다.
- 폼은 `ProcessCmdKey`로 Enter·Tab을 가로챈다. 버튼도 `TabStop=false`로 둔다. 스캐너가 보내는 Enter가 포커스 잡힌 버튼을 누르는 오작동을 막기 위해서다.

바코드 체계(`BarcodeParser`):

| 종류 | 형식 | 예 |
|---|---|---|
| 트레이 | `T[A-Z]?\d{3,6}` | TD005 |
| 셀 | `C[A-Z]\d{6,}` | 안내만 한다 |
| 명령 | `CMD:IN`·`CMD:OUT`·`CMD:REFRESH` | |
| 사원증 | `U:{id}` | U:op.park |

## 장애 시 동작
- **같은 스캔의 재시도는 한 번만 처리된다.** 단말은 스캔마다 `ScanId`를 만든다. 통신 실패·타임아웃·503이면 그 ScanId를 기억해 두고, 같은 트레이를 다시 스캔하면 같은 ScanId로 다시 보낸다. 서버는 이 값을 설비 이벤트 멱등 키(`TERM:{ScanId}`)로 쓴다. 실제 왕복은 Mes.Api.Tests `TerminalClientTests`로 확인했다.
- **오프라인 큐는 두지 않는다.** 연결이 끊기면 "다시 스캔" 안내를 띄우고 하단에 연결 상태(✖)를 표시한다. 트레이를 물리적으로 옮긴 뒤 서버가 나중에 거절하면 되돌릴 방법이 없기 때문이다(판단 기록 [30]).
- 처리 중에 들어온 스캔은 버린다(대기열 없음). 같은 트레이를 같은 모드로 3초 안에 다시 읽으면 무시한다(스캐너 이중 읽기).
- 화면은 15초마다 새로고침한다. 처리 중에는 건너뛴다. 실시간 푸시(SignalR)는 단말에 붙이지 않았다. 단말이 30대이고 변화가 분 단위라 주기 조회로 충분하다고 봤다. report 후속 과제다.

## 버전·원격 설정 (31단계)
시작 순서: 버전 확인(익명) → 필수면 차단 화면(`BlockedForm`) → 사원증 로그인 → 체크인(원격 설정 적용) → 작업. 작업 중에는 10분마다 체크인한다. 자세한 내용은 docs/TERMINAL_DEPLOYMENT.md에 있다. 차단 화면은 `--demo --as-version 0.9.0`으로 띄워 볼 수 있다.

## 실행
```bash
Mes.WinForms.exe --demo
```
서버 없이 메모리 데모로 띄운다. CHG-03의 과온 알람과 사유 미입력 상태를 흉내 낸다.

```bash
Mes.WinForms.exe --demo --capture docs/screenshots/terminal/station.png
```
화면을 PNG로 저장하고 종료한다(CI용).

아래는 windows CI(716f914)가 만든 캡처다. 차단 화면은 `--as-version 0.9.0` 으로 띄웠다.

![단말 작업 화면](screenshots/terminal/station.png)
![업데이트 필요 차단 화면](screenshots/terminal/blocked.png)

```bash
Mes.WinForms.exe --api http://localhost:5000 --equipment CHG-03
```
실서버(데모 시드 API)에 붙는다. 실행 폴더의 `terminal.json`(apiBaseUrl, equipmentId, terminalId, refreshSeconds)보다 명령줄 인자가 우선한다. 토큰과 비밀번호는 저장하지 않는다.

## 테스트
| 위치 | 개수 | 다루는 것 |
|---|---|---|
| `tests/Mes.Terminal.Tests` | 65 (31단계 업데이트 게이트·원격 설정·패키지 검증 6 포함) | 웨지 판정(속도 경계 50ms, 끊김, 길이, 제어 문자), 바코드 분류, Presenter(투입·배출·모드 바코드·이중 읽기 창·처리 중 스캔 폐기·통신 실패 후 같은 ScanId 재전송·업무 거절 문구·사유 기본 선택·알람 확인·오프라인 표시), 화면 모델 문구·색, 오류 코드별 작업자 문구, 사원증 로그인, `HttpTerminalApi`의 ProblemDetails 해석·network 분류·Bearer, 데모 API 전체 흐름 |
| `tests/Mes.Application.Tests/StationServiceTests` | 6 | 유형별 투입·배출 규칙, 보류·공정 불일치·권한 거절, 같은 ScanId 재시도 |
| `tests/Mes.Api.Tests/TerminalClientTests` | 1 | 실제 `HttpTerminalApi` + Presenter ↔ API 왕복(로그인 → 스냅샷 → 투입 → 알람 확인 → 사유 입력 → 422 → 403) |

WinForms 화면 자체(배치·글자 잘림)는 리눅스에서 확인하지 못했다. windows CI 캡처(37단계)로 확인한다.
