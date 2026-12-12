# 관측성(32단계) — 로그·헬스·지표

> 개인 프로젝트 / 가상 공장. 임계값은 가상 공장 기준 **가정**이며 실제 공장 측정값이 아님.

## 한눈에

| 무엇 | 어디 | 인증 | 누가 보나 |
|---|---|---|---|
| 프로세스 살아 있음 | `GET /health/live` | 익명 | 오케스트레이터(재시작 판단) |
| 서비스 가능(DB 연결) | `GET /health/ready` | 익명 | 로드밸런서·오케스트레이터(트래픽 판단) |
| 구성요소별 업무 상태 | `GET /api/v1/ops/health` | ViewDashboard | 운영자·당직(RUNBOOK 첫 화면) |
| 지표 JSON | `GET /api/v1/ops/metrics?windowMinutes=15` | ViewDashboard | 웹 대시보드 |
| 수집기 하트비트(B-4) | `GET /api/v1/ops/collectors` | ViewDashboard | 당직(RUNBOOK §1) |
| Prometheus 텍스트 | `GET /metrics` | ViewDashboard (`Mes:Metrics:AllowAnonymous=true` 면 익명) | 스크레이퍼 |
| 구조화 로그 | 콘솔(Serilog), `Mes:Logging:Json=true` 면 한 줄 JSON(CLEF) | — | 로그 수집기 |

## 왜 ready 에 ERP 를 넣지 않았나
ERP 가 죽었을 때 MES 를 재시작해도 고쳐지지 않는다. 오히려 현장 단말·수집기가 동시에 끊긴다.
ERP 실적은 아웃박스에 쌓였다가 복구 후 나간다(27단계). 그래서 ERP 상태는 `erp-outbox` 구성요소로 **알리기만** 하고, 재시작 판단(`ready`)은 DB 만 본다.

## 구성요소 판정(`OpsHealth.Evaluate`, 순수 함수 — 테스트 `OpsMetricsTests.헬스판정_임계값_경계`)

| 구성요소 | 지표 | 저하(Degraded) | 이상(Unhealthy) | RUNBOOK 상황 |
|---|---|---|---|---|
| `collection` | 수집 지연 p95(설비 발생→MES 수신) | ≥ 30s | ≥ 300s | 수집기 끊김 / DB 지연 |
| `equipment-link` | 통신 확인 필요·두절 설비 수 | ≥ 1대 | — | 수집기 끊김 |
| `erp-outbox` | 실패 큐, 가장 오래된 미전송 나이 | 실패 큐 ≥ 1 또는 ≥ 30분 | ≥ 4시간 | ERP 연동 실패 |
| `downtime-reason` | 사유 입력 기한 지난 비가동 | ≥ 1건 | — | (현장 운영) |
| `terminals` | 필수 업데이트 대상 단말 | ≥ 1대 | — | 잘못된 단말 배포 |
| `collector` | 하트비트 끊긴 수집기(90 s 넘게 소식 없음), 수집기 실패 큐, 가장 오래된 미전송 나이 | 끊김 ≥ 1대 또는 실패 큐 ≥ 1 또는 ≥ 300s | — | 수집기 끊김 |

임계값은 `Mes:Ops:Thresholds` 설정으로 바꾼다(예: `Mes__Ops__Thresholds__CollectionP95DegradedSeconds=10`).
- 30초: 현황판 갱신이 작업자 눈에 '늦다'고 느껴지는 수준(가정).
- 4시간: ERP 실적 마감(교대 단위) 전에 사람이 개입할 시간(가정).

## 지표 정의

- **수집 지연** = `ProcessedEquipmentEvents.ReceivedAt − OccurredAt`(초)
  - 수집기의 디스크 버퍼 대기, 재전송, 네트워크를 모두 포함한 끝단 지연이다.
  - OccurredAt 은 수집기가 설비 시계 오차를 보정한 값이다(19·20단계).
  - 백분위는 최근접 순위(nearest-rank)로 계산하고, 표본이 없으면 값을 내지 않는다. 0으로 내면 '지연 0'으로 오해한다.
- **처리량** = 창 안 수신 이벤트 수 / 창(분).
- **실패 큐** = 아웃박스 Pending / Failed(재시도 중) / DeadLetter(사람 개입) + 가장 오래된 미전송 나이.
- **HTTP 요청** = `mes_http_request_duration_ms` 히스토그램.
  - 라벨은 method, route, status.
  - route 는 **경로 템플릿**(`/api/v1/trays/{trayId}/start`)이다. 트레이·셀 ID 가 라벨로 새어 시계열이 폭증하는 것을 막는다. 테스트로 확인했다.
  - 값은 프로세스 메모리에 두므로 재시작하면 0부터 다시 센다.
- **수집기 하트비트**(B-4, [PREDICTIVE.md](../PREDICTIVE.md) §6) = 수집기가 30 s 마다 `POST /api/v1/equipment/collector-heartbeat` 로 보내는 버퍼 미전송·실패 큐·가장 오래된 미전송 나이·설비 수.
  - 수집기마다 마지막 1건만 둔다. 받은 시각은 MES 시계 기준이고 90 s 넘게 없으면 끊김이다.
  - Prometheus: `mes_collectors`, `mes_collectors_stale`, `mes_collector_buffer_pending`, `mes_collector_dead_letters`, `mes_collector_oldest_pending_seconds`.
  - 하트비트를 보낸 수집기가 하나도 없으면(미배포·구버전) `collector` 는 정상으로 둔다 — 기존 `equipment-link`·`collection` 판정이 그대로 일한다.
- 그 밖: 활성 치명 알람(근본 원인만), 사유 대기 비가동(기한 지남 여부), 활성 단말·구버전 비율(AS-08).

## 로그

- 요청마다 한 줄을 남긴다: `HTTP {RequestMethod} {Route} → {StatusCode} {Elapsed}ms`.
  - 속성: TraceId, UserId, Route.
  - TraceId 는 ProblemDetails 의 `traceId` 와 같은 요청 식별자다. 작업자가 본 오류 화면에서 서버 로그로 바로 찾아간다.
- 로그 수준
  - 5xx·예외: Error.
  - `/health`, `/metrics`: Verbose. 스크레이프 소음 때문에 기본 출력에서 빠진다.
  - Microsoft.AspNetCore / EF: Warning 이상만.
- 요청·응답 본문과 헤더는 **기록하지 않는다**. 토큰·비밀번호·연결 문자열이 로그로 새는 경로를 원천 차단한다.
- 수준 조정: `Serilog:MinimumLevel:Override:Mes.Application=Debug`(환경변수 `Serilog__MinimumLevel__Override__Mes.Application=Debug`).

## 시험해 보기
```bash
curl -s localhost:5000/health/ready
```
```bash
TOKEN=$(curl -s -X POST localhost:5000/api/v1/auth/token -H 'content-type: application/json' -d '{"userId":"sv.choi"}' | jq -r .accessToken)
```
```bash
curl -s -H "Authorization: Bearer $TOKEN" localhost:5000/metrics | grep -v '^#'
```

## 하지 않은 것(이유)
- OpenTelemetry 내보내기(트레이스·OTLP)는 하지 않았다.
  - 단일 API 프로세스 + 수집기라 분산 추적 이득이 작다.
  - 의존성을 늘리지 않으려고 Prometheus 텍스트를 직접 만들었다(`PrometheusText`). 형식은 테스트가 한 줄씩 검사한다.
- 수집기 프로세스 자체의 지표(버퍼 길이·재연결 횟수)는 MES 쪽 지연·stale 로 **간접** 관측한다.
  - 수집기 하트비트와 버퍼 지표 노출은 report 후속 과제로 남긴다.
- 알림 규칙(Alertmanager)·대시보드(Grafana) 파일은 만들지 않았다. 임계값과 대응은 [RUNBOOK.md](RUNBOOK.md)에 있다.
- 지표 조회 비용(15분 창 이벤트 전체 로드)은 **미측정**이다.
  - 가상 공장 기준 15분 이벤트는 수백 건 수준(가정)이다.
  - 규모가 커지면 DB 집계나 수신 시점 히스토그램으로 바꿔야 한다.
