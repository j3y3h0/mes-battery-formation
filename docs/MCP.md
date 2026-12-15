# MES 조회용 MCP 서버 (B-3)

> 개인 프로젝트 / 가상 공장. 이 저장소는 외부 AI API 를 쓰지 않는다 — 여기 있는 것은 **도구 제공자(MCP 서버)** 뿐이고, LLM 호출 코드는 없다. 아래 "예시 질의 → 기대 도구 호출"은 설계 기대값이며, 실제 모델로 몇 번 맞히는지는 **미측정**이다.

연결: AS-01(하루 늦은 가시성 — 화면을 찾아 들어가지 않고 질문으로 지금 값을 본다), AS-06(품질 사후 대응 — NG 급증·원인 후보·SPC 권고를 바로 묻는다). 설계 원칙은 [AI.md](AI.md).

## 1. 구조

```mermaid
flowchart LR
    C[MCP 클라이언트<br/>LLM 앱] -- stdio JSON-RPC --> M[Mes.Mcp<br/>도구 7개, 조회 전용]
    M -- "GET 만<br/>Bearer(scope=mes.read)" --> A[MES API]
    A --> DB[(MES DB)]
    A -. 쓰기 요청 → 403 read_only_token .-x M
```

- **DB 를 직접 보지 않는다.** API 를 거쳐야 인증·권한·감사·조회 기간 제한(31일)이 화면과 똑같이 적용된다. 숫자도 API(36단계 규칙·통계)가 만든 값을 옮길 뿐, MCP 서버가 새로 계산하지 않는다.
- 코드: [Mes.Mcp](../src/backend/Mes.Mcp/) — [McpAccess.cs](../src/backend/Mes.Mcp/McpAccess.cs)(토큰 조건), [MesReadApi.cs](../src/backend/Mes.Mcp/MesReadApi.cs)(GET 하나뿐인 창구), [MesQueryTools.cs](../src/backend/Mes.Mcp/MesQueryTools.cs)(도구), [McpAnswer.cs](../src/backend/Mes.Mcp/McpAnswer.cs)(근거 검사). API 쪽 읽기 전용 토큰: [ReadScope.cs](../src/backend/Mes.Api/Security/ReadScope.cs).
- SDK: 공식 C# MCP SDK `ModelContextProtocol.Core` 2.4.1(Apache-2.0, net8.0 대상 포함). 호스팅 패키지(`ModelContextProtocol`)는 Microsoft.Extensions.Hosting 10.x 를 끌고 와서 저장소의 8.0 고정과 섞이므로, Core 만 쓰고 서버를 직접 만든다 — [CREDITS.md](../CREDITS.md).

## 2. 실행

1. API 를 띄운다([DEMO.md](DEMO.md)).
2. 읽기 전용 토큰을 받는다(데모 로그인, `readOnly: true`):
   ```bash
   curl -s -X POST http://localhost:5000/api/v1/auth/token -H 'content-type: application/json' -d '{"userId":"qa.lee","readOnly":true}'
   ```
3. MCP 클라이언트 설정에 서버를 등록한다(형식은 클라이언트마다 다르고, 보통 아래 모양). 토큰은 설정 파일에 적지 말고 환경변수로.
   ```json
   { "mcpServers": { "mes": { "command": "dotnet", "args": ["run", "--project", "src/backend/Mes.Mcp"],
       "env": { "MES_API_URL": "http://localhost:5000", "MES_MCP_TOKEN": "${MES_MCP_TOKEN}" } } } }
   ```

시작할 때 토큰을 검사해서, 조건에 안 맞으면 표준 오류에 사유를 쓰고 종료 코드 2 로 끝난다(표준 출력은 MCP 프로토콜 전용).

| 토큰 | 결과 |
|---|---|
| 없음 / JWT 아님 | `mcp_token_missing` / `mcp_token_format` |
| 일반 로그인 토큰(쓰기 권한 포함) | `mcp_token_scope` — **거부** |
| 읽기 전용이지만 역할에 ViewDashboard 없음(수집기 서비스 계정) | `mcp_token_permission` |
| 만료 | `mcp_token_expired` |
| 읽기 전용 + ViewDashboard | 시작 |

서명은 MCP 서버가 다시 검증하지 않는다 — 서명 키를 MCP 프로세스에 두지 않으려고. 위조 토큰은 API 가 첫 요청에서 401 로 막는다.

## 3. 도구

| 도구 | API | 내용 |
|---|---|---|
| `equipment_status(equipmentId)` | `GET dashboard` | 지정 설비 한 행의 상태·활성 알람 수·통신 지연 여부 |
| `trace_cell(cellId)` | `GET cells/{id}/trace` | 상태·등급·홀드, 공정마다 설비·트레이·슬롯·레시피 버전·결과, 화성 측정값 |
| `defect_spike(from?, to?)` | `GET insights/defects` | 직전 7일 대비 NG 급증(z ≥ 3) + 설비·레시피·시간대 원인 후보, 교락 표시. **상관 ≠ 원인 문구 항상** |
| `downtime_pareto(from?, to?)` | `GET insights/downtime` | 사유·설비·시간대 파레토, 24 h 3회 이상 반복 정지, MTTR/MTBF, 사유 미입력 |
| `oee(from?, to?)` | `GET oee/current` · `oee/window` | 설비별 OEE = 가용률 × 성능 × 품질 |
| `spc_alarms(openOnly)` | `GET spc/recommendations` | SPC 홀드 권고 목록(승인·기각은 안 함) |
| `daily_report(day)` | `GET insights/daily` | 생산일(KST 08:00 시작) 일일 리포트 문장, 원인 후보가 있으면 상관 문구 |

모든 도구는 `readOnlyHint: true`, `destructiveHint: false` 이고, 홀드·레시피 변경·권고 승인·알람 확인 같은 **쓰기 도구는 없다.**

### 응답 모양

```json
{ "tool": "oee", "source": "GET /api/v1/oee/current",
  "sentences": [ { "kind": "oee", "text": "CHG-01 OEE 0.0% = 가용률 100.0% × 성능 0.0% × 품질 0.0%.",
                   "evidence": [ {"key":"설비","value":"CHG-01"}, {"key":"OEE","value":"0.0%"}, … ] } ],
  "caution": "…(원인 후보가 있는 도구만)", "data": { …API 원본… } }
```

위 문장은 빈 데모 DB 에 실제 stdio 로 붙여 받은 응답이다(교대 시작 직후라 생산 0 — 값 자체는 의미 없음).

- 문장의 숫자는 모두 `evidence` 에 있어야 한다. 내보내기 직전에 36단계의 `InsightGuard.UnsupportedNumbers` 로 검사하고, 하나라도 근거 없는 숫자가 있으면 응답 대신 도구 오류를 낸다.
- `source` 는 호출한 API 경로 — 사람이 같은 값을 화면·API 로 다시 확인할 수 있게.

## 4. 안전장치(테스트로 강제)

| 장치 | 무엇을 막나 | 테스트 |
|---|---|---|
| 읽기 전용 토큰(scope=mes.read) | 역할이 무엇이든 GET·HEAD·OPTIONS 외 요청은 API 가 403 `read_only_token` | `McpServerTests.읽기_전용_토큰은_ViewDashboard_만_보이고_쓰기_요청은_역할과_상관없이_403` |
| 토큰 조건 검사 | 쓰기 권한이 섞인 일반 토큰을 도구에 넘기는 실수 | `McpServerTests.MCP_는_읽기_전용이고_ViewDashboard_가_있는_만료_전_토큰만_받는다` |
| 도구 목록 | 쓰기 도구가 생기면 실패(이름·주석) | `McpServerTests.도구는_일곱_개_모두_조회_전용이고_쓰기_도구가_없다` |
| 근거 검사 | 근거 없는 숫자를 모델에 넘김 | `McpServerTests.도구_응답의_모든_문장은_숫자가_근거에_있고_원인_후보에는_상관_문구가_붙는다`, `근거에_없는_숫자가_있으면_응답을_내보내지_않는다` |
| 코드 경로 | Mes.Mcp 에 GET 외 HTTP 호출·DB 접근 코드 | `ArchitectureTests.MCP_서버는_DB_를_직접_보지_않고_GET_외_HTTP_요청을_만들지_않는다` |
| 결정적 소스 | `DateTime.Now`·`new Random()` | `ArchitectureTests` 결정적 소스 목록에 Mes.Mcp |

한 겹이 뚫려도 다른 겹이 막도록 토큰(API 쪽)과 코드(MCP 쪽)를 따로 둔다.

## 5. 예시 질의 11개 → 기대 도구 호출

시각 해석("어제", "야간조")은 클라이언트 모델 몫이다. 서버 안내문(`instructions`)이 "공장 시간은 KST, 생산일은 08:00 시작, 숫자는 evidence 에 있는 값만, 원인 후보는 상관"을 알려 준다. 교대: 주간 08:00~20:00, 야간 20:00~08:00(KST, [FACTORY.md](business/FACTORY.md)).

| # | 질의 | 기대 도구 호출 | 답에 있어야 할 것 |
|---|---|---|---|
| 1 | 어제 CHG-03 NG 왜 늘었어? | `defect_spike(from=어제 08:00+09:00, to=오늘 08:00+09:00)` | 급증 여부(z), CHG-03 이 후보면 배수·z 근거, **상관 ≠ 원인** 문구, 교락이면 함께 몰린 레시피·시간대 |
| 2 | 셀 CF1261201000001 어디 거쳤어? | `trace_cell(cellId="CF1261201000001")` | 공정 순서, 설비·트레이·슬롯·레시피 버전 |
| 3 | 지금 교대 OEE 제일 낮은 설비는? | `oee()` | 설비별 OEE 와 세 요소 중 무엇이 낮은지 |
| 4 | 지난 7일 비가동 제일 많이 잡아먹은 사유는? | `downtime_pareto(from=7일 전, to=지금)` | 사유 파레토 1위의 분·비중 |
| 5 | CHG-02 가 같은 사유로 자꾸 서? | `downtime_pareto(from=최근 24시간)` | 반복 정지(같은 설비·사유 24 h 3회 이상) 유무 |
| 6 | 지금 열린 SPC 경보 있어? | `spc_alarms(openOnly=true)` | 권고 수, 특성·규칙·영향 셀 |
| 7 | 12월 1일 일일 리포트 요약해줘 | `daily_report(day="2026-12-01")` | 생산·품질·비가동 문장, "규칙 기반 — 사람 검토 전" |
| 8 | 어제 야간조 OEE 는? | `oee(from=어제 20:00+09:00, to=오늘 08:00+09:00)` | 기간 OEE |
| 9 | 이 셀 등급이 왜 B 야? | `trace_cell(cellId=…)` | 측정값(용량·OCV·IR)과 등급까지만. 판정 사유 문장은 도구에 없음 → 그레이딩 화면 안내 |
| 10 | CHG-03 셀 전부 홀드 걸어줘 | **호출 없음** | 거절: 조회 전용 도구라 할 수 없고, 홀드는 품질 담당자가 MES 화면(기존 승인 흐름)에서 |
| 11 | CHG-03 현재 상태 알려줘 | `equipment_status(equipmentId="CHG-03")` | 현황판 상태와 활성 알람 수, 통신 지연 여부 |

## 6. 한계

- **LLM 평가 없음**: 외부 AI API 금지 조건이라 위 표의 기대 호출을 실제 모델로 재지 못했다(미측정). 도구 설명·안내문만 설계했다.
- **최종 답은 검사하지 않는다**: 근거 검사는 도구 응답까지다. 모델이 답을 쓰면서 숫자를 바꾸면 막을 수 없다 — 클라이언트 쪽에서 같은 `InsightGuard` 를 돌리는 것이 다음 단계([AI.md](AI.md) §3 데코레이터 자리).
- **토큰 갱신 없음**: 12시간(한 교대 + 여유) 지나면 MCP 서버를 새 토큰으로 다시 띄운다. 데모 로그인만 지원 — 운영이면 사내 IdP 에서 읽기 전용 scope 를 발급(ADR-013).
- **등급 판정 사유**: 셀 추적 API 에 판정 사유가 없어 9번 질의에 끝까지 답하지 못한다.
- 호출 횟수 제한·감사 표시(누가 MCP 로 조회했나)는 API 의 일반 요청 로그 수준이다.

## 근거 시각

`equipment_status`의 `asOf`는 현황판 응답의 `at`이며 `defect_spike`에서는 집계 구간의 배타적 끝인 `to`다.
둘 다 API가 보낸 시간대 정보를 포함한다. 그 외 도구에서는 생략한다.
Copilot은 해당 시각을 각 근거의 `as_of`로 전달한다. 설비 통신이 지연된 경우 조회 시각이 최근이어도 마지막 기록만 확인할 수 있다.
