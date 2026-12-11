# progress.md — 재개용 진행 기록

> 개인 프로젝트 / 가상 공장. 다음 세션은 이 파일만 읽고 "다음에 할 것"부터 이어간다.
> 환경 준비: `scripts/dev-env.sh` (dotnet 8 SDK 경로, MSSQL 컨테이너) 참고.

## 다음에 할 것
- 2단계: docs/business/FACTORY.md

## 끝난 것
| 단계 | 내용 | 해결한 AS-IS 문제 | 커밋 |
|---|---|---|---|
| 1 | 모노레포 뼈대, Directory.Build.props(Nullable, 경고=에러, CPM), .editorconfig, 아키텍처 테스트 | AS-09(테스트 불가 구조)의 기반: IClock/IRandom 주입 강제 | (이 커밋) |

## 판단 기록
- [1] 컨테이너에 .NET SDK 가 없어 dotnet-install.sh 로 /opt/dotnet 에 8.0.428 설치. NuGet 최신 버전이 net10 전용이라 Directory.Packages.props 에 8.x 버전을 고정(CPM).
- [1] docker 데몬을 직접 띄워 MSSQL 2022 컨테이너를 로컬에서 실행할 수 있음을 확인 → Category=MsSql 테스트를 로컬에서도 돌린다. SA 비밀번호는 매 실행 랜덤 생성, 환경변수(MES_MSSQL_CONNECTION)로만 전달.
- [1] 프로젝트 구성: 요구된 8개 외에 `Mes.BusinessCase`(ROI 계산, 5단계), `Mes.Terminal.Presentation`(WinForms Presenter 를 net8.0 으로 분리해 리눅스에서 테스트) 추가.
- [1] "DateTime.Now 금지"는 분석기 대신 아키텍처 테스트(소스 정규식 + 참조 어셈블리 검사)로 강제. 이유: 커스텀 분석기는 유지비가 크고, 테스트는 실패 메시지가 명확함.
- [1] 테스트 프레임워크: xUnit + 기본 Assert. FluentAssertions 는 v8부터 상용 라이선스라 제외.
