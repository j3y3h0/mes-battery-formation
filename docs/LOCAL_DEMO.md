# 로컬 가상 공장 실행과 개발 계획

두 저장소의 최신 main을 같은 상위 폴더에 나란히 둔다. Formation만 사용할 때는 Copilot 저장소가 필요 없다.
Windows PowerShell과 Linux 셸 모두 Formation 저장소 루트에서 실행한다. Python 명령은 설치 환경에 따라 py 또는 python3을 사용해도 된다.

## 준비

- Formation에 .NET 8 SDK, Node.js 20 이상과 npm, Python 3.10 이상이 필요하다.
- Copilot 연동에는 uv와 Python 3.12 환경이 추가로 필요하다. uv가 Copilot의 잠금 파일에 맞춰 가상 환경을 구성한다.
- 처음에는 NuGet, npm, Python 패키지를 내려받을 인터넷 연결이 필요하다. DB 연결 문자열, Docker, 모델 키와 별도 시드 작업은 필요 없다.

## 실행

아래 명령 중 하나를 선택한다.

```sh
# Formation API와 웹
python scripts/local_demo.py

# Formation API와 웹, MCP, Copilot
python scripts/local_demo.py --copilot ../mes-battery-copilot
```

1. 준비 메시지가 뜨면 [로그인 화면](http://127.0.0.1:5300/login)을 열고 반장 sv.choi를 선택한다.
2. 대시보드와 설비별 OEE를 확인한다. 연동 모드에서는 Copilot에서 “현재 교대 설비별 OEE 알려줘”를 선택하고 전송한다. 근거를 누르면 API에서 조회한 값을 볼 수 있다.
3. qa.lee와 op.park로 각각 로그인해 “CHG-03 용량 미달 8D 근본 원인”을 질문한다. 품질 담당자에게만 8D 보고서가 검색된다.
4. 터미널에서 Ctrl+C로 종료한다. 재시작하면 새 서명 키와 가상 이력을 생성한다. 이전 탭에 세션이 남아 있으면 로그아웃하고 다시 로그인한다.

## 생산 시나리오 선택

실행할 때 `--scenario`로 시작 상태를 지정한다. 생략하면 기존 종합 데모인 `mixed`가 열린다.
로그인 화면과 현황판에서 시나리오와 시드를 확인할 수 있다. 다른 상황을 보려면 Ctrl+C로 종료하고 다시 실행한다.

| 옵션 | 시작 직후 최근 24시간 불량 | 현황판에서 확인할 내용 |
|---|---|---|
| `normal` | 0 / 64셀 | CHG-03 가동, 열린 알람 0건 |
| `spike` | 17 / 64셀 | 불량 급증 표시, CHG-03에서 32셀 중 16셀 불량 |
| `fault` | 0 / 64셀 | CHG-03 과온 알람 정지, 비가동 사유 입력 필요 |
| `mixed` | 기존 종합 이력 | 도어 인터록, 과온 알람, SPC 이탈 등 |

```sh
python scripts/local_demo.py --scenario normal
python scripts/local_demo.py --scenario spike --seed 73 --copilot ../mes-battery-copilot
python scripts/local_demo.py --scenario fault
```

세 비교 시나리오는 최근 24시간과 그 직전 7일에 각각 64셀의 판정 이력을 생성한다.
비교 기간의 불량은 0건이다. 급증 시나리오는 CHG-03의 16셀과 CHG-04의 1셀에 52.5 Ah를 입력한다.
기존 P55 판정 기준의 최저 용량 53 Ah에 미달하므로 불량으로 분류된다. 설비별 집중도는 조사 단서이며 고장 원인을 확정하지 않는다.

`--seed`는 0부터 2147483647까지의 정수이며 기본값은 34다. 같은 시나리오와 시드로 셀 측정값을 재현할 수 있다.
시각은 실행 시점을 기준으로 잡으므로 교대별 OEE와 경과 시간은 달라질 수 있다. 시뮬레이터가 새 셀을 계속 생산하지 않으므로 시간이 지나면 최근 24시간 집계에서 판정 이력이 빠진다.

## 자동 점검

자동 점검은 동일한 명령에 `--check`를 붙인다. 웹 로그인 페이지와 인증된 대시보드 응답을 확인하고, 연동 시 OEE 도구 호출·근거·역할별 문서 접근도 검사한 뒤 종료한다.

```sh
python scripts/local_demo.py --scenario spike --copilot ../mes-battery-copilot --check
```

연동 모드에서는 “CHG-03 현재 상태 알려줘”를 선택해 설비 상태·활성 알람 수·통신 지연 여부를 확인할 수 있다.
`--check`는 현황판의 CHG-03 행과 스트리밍 답변·근거 원문을 대조한다. `fault`에서는 Alarm과 1건, `normal`에서는 Running과 0건을 확인한다.
통신이 지연되면 표시된 상태는 마지막 수집값일 수 있다. 원인은 별도 확인이 필요하다.

연동 점검은 웹의 `/api/copilot/chat`으로 최근 24시간 불량 현황을 질문한다.
현황판이 사용하는 `/api/v1/insights/defects`의 전체 불량 수와 설비별 후보 집계를 MES 문장, 근거 ID, 원문, 스트리밍 답변과 대조한다.
규칙 모델의 응답 형식이 바뀌거나 근거가 누락되거나 대체 답변이 나오면 실패한다.
시작 직후의 고정 이력에 대해 검사하며, OEE는 도구 호출 성공과 근거 유무까지 확인한다.

### 브라우저에서 인용과 장애 복구 확인

Formation 루트에서 첫 명령을 실행한 채로 두 번째 터미널에서 나머지 명령을 실행한다.
Playwright가 사용할 Chromium이 설치되어 있으면 설치 단계는 생략할 수 있다.
시스템 Chromium을 쓰려면 `CHROMIUM_PATH`에 실행 파일 경로를 지정한다.

```sh
# 터미널 1
python scripts/local_demo.py --scenario spike --copilot ../mes-battery-copilot

# 터미널 2
cd src/web
npx playwright install chromium
npx playwright test --config playwright.memory.config.ts
```

반장으로 로그인한 뒤 현황판에서 전체 및 불량 집중 설비의 수치를 읽는다. 채팅에서 각각의 인용 버튼을 눌러 동일한 값과 출처가 보이는지 검사한다.
수치·설비·출처·인용·스트림이 달라질 때 실패하는지 확인하려면 Formation 루트에서 아래 단위 테스트를 실행한다.

```sh
python -m unittest discover -s tests -p test_demo_consistency.py
```

[Copilot 100문항 재평가](https://github.com/j3y3h0/mes-battery-copilot/blob/main/eval/results/baseline-memory-d3/report.md)는 고정 가상 도구와 BM25 검색으로 별도 수행했다.

웹 5300, API 5100, 연동 시 Copilot 5810 포트가 필요하다. 포트가 사용 중이면 해당 서비스를 확인한다.
[API 준비 상태](http://127.0.0.1:5100/health/ready)와 [연동 채팅 준비 상태](http://127.0.0.1:5810/readyz)를 개별 확인할 수 있다.
Copilot 단독 실행법은 [Copilot README](https://github.com/j3y3h0/mes-battery-copilot#readme)에 있다.

### 장애가 발생했을 때

- 사용자 토큰이 만료되거나 현재 토큰으로 보낸 요청이 401을 받으면 대화와 세션을 지우고 로그인 화면으로 이동한다. 다시 로그인한 뒤 새 질문을 보낸다.
- MES 조회에 실패하면 로그인과 작성한 질문을 유지한다. 연결이 복구되면 전송을 다시 누른다. 실패한 질문과 미완성 답변은 다음 대화 이력에 넣지 않는다.
- MES 조회 서비스 인증 오류가 표시되면 서비스 계정 권한을 확인한다. 로컬 데모는 종료 후 재시작해 서비스 토큰을 새로 발급받고 다시 로그인한다.

브라우저 시험은 채팅 경로에 연결 오류 이벤트와 401을 각각 한 번 주입한다. 재전송과 재로그인 후 조회는 실행 중인 메모리 데모로 검증한다.
사용자 토큰의 시간 만료와 이전 요청의 늦은 401은 웹 단위 시험에서 검증한다.

## 확인할 수 있는 범위

- Formation은 Development에서만 EF Core InMemory를 사용한다. SQL 연결이나 SQLite 파일 없이 가상 이력으로 시작한다. 프로세스를 종료하면 변경 내용과 감사 기록이 사라진다.
- 연동 모드는 MES 로그인 토큰을 검증하고, 설비 조회에는 별도 읽기 전용 서비스 토큰을 쓴다. Copilot이 문서를 메모리에서 검색한다. 규칙 기반 응답이며 외부 모델을 호출하지 않는다.
- PLC 실시간 투입, 수집기, ERP 동기화는 시작하지 않는다. 실제 SQL 트랜잭션·제약 조건·대량 삭제·성능은 이 모드에서 검증할 수 없다. 기존 DB 기반 시뮬레이션은 `scripts/demo.sh`를 사용한다.
- 이 모드는 로컬 개발 전용이다. 데모 계정으로 로그인할 수 있으므로 외부에 공개하지 않는다.

## 고도화 순서

| 단계 | 구현 범위 | 완료 기준 |
|---|---|---|
| D-1 완료 | 두 앱 단독 및 통합 메모리 실행 | DB 없이 대시보드, OEE, 역할별 문서 조회 성공 |
| D-2 완료 | Formation에 정상·불량 급증·설비 중단 시나리오 선택 추가. Copilot은 쓰기·개인정보 요청 거절 개선 | 같은 시드에서 설비별 수치가 재현되고 거절 요청에 도구 호출이 없음 |
| D-3 완료 | MES 화면과 채팅 수치 대조, 기존 100문항 재평가 | 같은 시간대·설비의 수치와 원문 일치, 정상 조회 오거절 및 권한 누출 건수 기록 |
| D-4 완료 | 서비스 중단·토큰 만료·재로그인 자동 시험 | 오래된 세션을 폐기하고 복구 후 새 조회 성공 |
| D-5 완료 | 설비별 상태·활성 알람·통신 지연 조회 | CHG-03 상태와 알람 수가 현황판·채팅 인용에서 일치하고 없는 설비는 추측하지 않음 |
| D-6 | 교대 인수인계용 조회 요약 | 설비 상태와 품질 지표를 각각 출처와 함께 표시하고 일부 조회 실패를 명시 |
| D-7 | 시나리오 반복 검증 | 정상·급증·고장 시나리오를 한 명령으로 실행하고 실패 항목을 구분 |

검증 완료와 공개 여부는 별도로 결정한다. 이 계획은 포트폴리오 게시를 포함하지 않는다.
