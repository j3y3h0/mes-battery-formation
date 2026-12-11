# DevExpress 전환 계획

> 개인 프로젝트 / 가상 공장. **DevExpress 라이선스 키가 없어서 표준 WinForms로 구현했다.** 이 문서는 키를 받았을 때의 전환 계획이다. 공수는 추정이고 측정하지 않았다.

## 왜 바로 쓰지 않았나
- DevExpress NuGet 피드는 개인 피드 키가 필요하다. 키는 커밋하지 않는다는 원칙이 있고, CI도 시크릿 없이 돌아가야 한다(37단계).
- 그래서 처음부터 **교체 지점을 좁게** 설계했다. 업무 규칙과 화면 상태는 `Mes.Terminal.Presentation`(net8.0, UI 참조 금지는 아키텍처 테스트로 강제)에 있고, 뷰는 `IStationView`·`ILoginView`만 구현한다.

## 바뀌는 것과 안 바뀌는 것
| 구분 | 파일 | 전환 시 |
|---|---|---|
| 안 바뀜 | `Mes.Terminal.Presentation/**` (Presenter, 웨지 디코더, 바코드, 화면 모델, 문구, HTTP 클라이언트) | 그대로 둔다. 테스트 59개도 그대로 통과해야 한다 |
| 안 바뀜 | 서버 `StationService`·API | 그대로 둔다 |
| 바뀜 | `Mes.WinForms/Ui.cs` | 컨트롤 생성 함수를 DevExpress 컨트롤로 바꾼다 |
| 바뀜 | `StationForm.cs`, `LoginForm.cs` | 기반 클래스와 레이아웃 컨트롤을 바꾼다. `IStationView` 구현부(Render/ShowFeedback/SetMode…)의 구조는 유지한다 |
| 새로 | `Mes.WinForms.DevExpress`(별도 프로젝트) 또는 빌드 조건 `UseDevExpress=true` | 아래 "빌드 분기" 참고 |

## 컨트롤 대응
| 현재(표준) | DevExpress | 비고 |
|---|---|---|
| `Form` | `XtraForm` (또는 `FluentDesignForm`) | 스킨 "WXI" + Touch UI 모드. 터치 크기를 스킨에서 일괄 키운다 |
| `Button`(Ui.BigButton) | `SimpleButton` | `AllowFocus=false`로 스캐너 Enter 오작동을 막는다(지금은 `TabStop=false`) |
| 사유 버튼 `FlowLayoutPanel` | `TileControl`/`TileBar` | 사유 그룹(DT-EQ/DT-MT…)별로 묶고 아이콘을 붙인다 |
| 트레이·알람 목록(Label 행) | `GridControl` + `TileView` | 행 템플릿으로 상태색과 아이콘을 표시한다. 알람 [확인]은 RepositoryItemButtonEdit |
| 결과 패널(Panel+Label) | `PanelControl` + `LabelControl`(HTML 텍스트) | 색 규칙은 `Ui.Fill(Tone)`을 그대로 쓴다(웹과 같은 팔레트) |
| 하단 상태 | `StatusStrip` → `RibbonStatusBar` 또는 `LabelControl` | |
| 소리 | `SystemSounds` | 그대로 둔다 |

## 빌드 분기 (키 없이도 CI가 돈다)
1. `Directory.Packages.props`에 DevExpress 버전을 조건부로 둔다: `Condition="'$(UseDevExpress)'=='true'"`.
2. `nuget.config`의 DevExpress 피드 URL은 **환경변수로만** 받는다(`%DEVEXPRESS_FEED%`). 리포지토리에는 키를 넣지 않는다.
3. CI의 windows 잡:
   - 시크릿 `DEVEXPRESS_FEED`가 있을 때만 `-p:UseDevExpress=true`로 빌드하고 캡처한다.
   - 시크릿이 없으면 지금의 표준 WinForms를 빌드하고 캡처한다. 포크 PR처럼 시크릿이 없는 환경에서도 초록이 된다.
4. 배포 산출물은 한 종류만 낸다(현장 혼재 방지). 31단계 버전 API의 `DownloadUrl`이 가리키는 패키지를 바꾼다.

## 순서와 공수 (추정)
| 순서 | 일 | 추정 공수 | 완료 기준 |
|---|---|---|---|
| 1 | 피드 키 발급, 빌드 분기, 시크릿 없는 CI 초록 유지 | 0.5일 | 두 분기 모두 빌드 경고 0 |
| 2 | `Ui.cs` → DevExpress 생성 함수, `XtraForm` 기반 | 0.5일 | 로그인·스테이션 화면이 뜬다 |
| 3 | 목록을 GridControl/TileView로, 사유를 TileControl로 | 1일 | `--demo --capture` 캡처를 표준판과 나란히 비교 |
| 4 | AutomationId 유지 확인(UI 자동화 스모크는 미구현 — CI 는 `--capture` 캡처만. FlaUI 등을 도입하면 이 이름으로 찾는다) | 0.5일 | `ModeIn`·`ModeOut`·`Reason_*`·`Ack_*`·`FeedbackTitle` 이름이 그대로다 |
| 5 | 현장 파일럿: 장갑 터치·밝은 조명에서 가독성 확인 | 미측정 | 현장 피드백 |

## 위험
- **AutomationId 변경**: DevExpress 컨트롤은 UIA 트리 모양이 다르다. UI 자동화 테스트를 만든다면 `Name`(AutomationId)으로만 찾게 작성한다(현재 미구현).
- **스캐너 Enter 처리**: `XtraForm`에서도 `ProcessCmdKey` 가로채기가 동작하는지 1단계에서 먼저 확인한다.
- **런타임 배포 크기 증가**: 단말 30대 배포 시간이 늘어난다. 31단계 배포 설계에 반영한다(미측정).
- **라이선스**: 개발자 수 기준 라이선스다. 런타임 배포는 로열티 없이 허용되는 것으로 알고 있지만 **계약서로 확인해야 한다**(report의 사용자 할 일).
