# ERP 인터페이스 명세 (26단계)

> **개인 프로젝트 / 가상 공장.** ERP 는 `src/backend/Mes.Erp.Mock` 의 **가상 ERP** 이며 특정 ERP 제품을 흉내내지 않는다.
> 저장위치 코드·오류 코드·규칙은 이 프로젝트를 위해 정한 가정이다.

## 1. 책임 경계
| 데이터 | 기준 원본(Master) | 다른 쪽 |
|---|---|---|
| 생산오더(수량·납기·품목) | **ERP** | MES 는 받아서 실행. MES 에서 ERP 오더를 단독 취소할 수 없다(8단계) |
| 작업지시 실행 상태·셀 단위 이력 | **MES** | ERP 는 모른다 |
| 생산 실적(양품·불량) | **MES** | ERP 는 누적 스냅샷을 받는다 |
| 재고 이동(공정 간) | **MES** 가 발생시킴 | ERP 는 자기 재고를 이동별로 갱신. 차이는 일일 대사(27단계)로 찾는다 |
| 자재 마스터·저장위치 | **ERP** | MES 품목은 ERP 품목의 부분집합 |

## 2. 인터페이스 목록
| ID | 방향 | 방식 | 트리거 | 멱등 키 | 계약(Mes.Contracts) |
|---|---|---|---|---|---|
| IF-01 | ERP → MES | MES 가 **pull**: `GET /erp/v1/work-orders?cursor={n}` | MES 주기 실행(ErpWorkOrderSync) | ERP 오더 번호(같은 오더 재수신 시 갱신만) | `ErpWorkOrderPage(Orders, NextCursor)`, `ErpWorkOrderDto` |
| IF-02 | MES → ERP | `POST /erp/v1/production-reports` | 작업지시 완료(아웃박스) | `MessageId` = `PRD:{작업지시}:{양품}:{불량}` | `ErpProductionReportDto` → `ErpAck` |
| IF-03 | MES → ERP | `POST /erp/v1/inventory-movements` | 재고 이동 발생(아웃박스) | `MessageId` = `INV:{이동 키}` | `ErpInventoryMovementDto` → `ErpAck` |
| IF-04 | MES → ERP | `GET /erp/v1/stock?item=` | 일일 대사(27단계) | — | `ErpStockDto[]` |

**왜 IF-01 은 pull 인가**: ERP 가 MES 로 push 하려면 MES 가 ERP 의 호출을 받는 공개 엔드포인트·인증·재시도를 ERP 쪽에 요구해야 한다. pull + 커서는 MES 혼자 재시작·장애 복구를 책임지면 된다(커서는 DB `IntegrationState` 에 저장). 대가는 지연(폴링 주기, 기본 1분 가정) — 생산오더는 분 단위 지연이 문제 되지 않는다(ADR 후보).

## 3. 메시지 규칙
### IF-02 생산 실적 = **누적 스냅샷**
- 값은 '이번에 늘어난 양'이 아니라 '지금까지의 합계'. 재전송·순서 뒤바뀜에 안전하다.
- ERP 는 `ReportedAt` 이 이미 받은 것보다 오래되면 `STALE`(200, 무시)로 응답.
- 재개(Reopen) 후 다시 완료하면 합계가 바뀌므로 새 MessageId 로 다시 보낸다.

### IF-03 재고 이동 = **이벤트(차분)**
- 이동 한 건 = 메시지 한 건. 순서가 바뀌면 ERP 재고가 일시적으로 음수가 될 수 있어 ERP 가 거절(`NEGATIVE_STOCK`) → MES 아웃박스는 **생성 순서대로** 보낸다(27단계 디스패처).
- 같은 MessageId 재전송은 `DUPLICATE`(200) — ERP 재고는 한 번만 바뀐다. 단 **거절(REJECTED)된 MessageId 는 기억하지 않는다** → 원인 해결 후 재처리하면 다시 평가된다(27단계에서 발견한 결함의 정정).

### 응답 코드
| HTTP | ErpAck.Status | 의미 | MES 처리(27단계) |
|---|---|---|---|
| 200 | `ACCEPTED` | 반영 | 완료 |
| 200 | `DUPLICATE` | 이미 반영(재전송) | 완료 |
| 200 | `STALE` | 더 최신 실적이 있어 무시 | 완료 |
| 422 | `REJECTED` + `ErrorCode` | 업무 거절 — 재시도해도 같다 | **실패 큐**(사람 확인 → 원인 수정 후 재처리 API) |
| 503·408·429·연결 실패·타임아웃 | — | 일시 장애 | **재시도**(지수 백오프) |
| 그 밖의 4xx | — | 계약 위반(버그) | 실패 큐 |

### 오류 코드
| 코드 | IF | 원인 | 조치 |
|---|---|---|---|
| `UNKNOWN_ORDER` | 02 | ERP 에 없는 오더 | 오더 번호 확인(IF-01 누락?) |
| `ORDER_CANCELLED` | 02 | ERP 에서 취소된 오더 | 생산관리와 협의(취소 후 생산?) |
| `QTY_EXCEEDS` | 02 | 실적 > 오더 수량 × 2 | 실적 오입력 확인 |
| `INVALID_QTY` | 02·03 | 음수·0 | 버그 |
| `UNKNOWN_ITEM` | 03 | ERP 자재 마스터에 없음 | ERP 마스터 등록 |
| `UNKNOWN_LOCATION` | 03 | 저장위치 매핑 없음 | 매핑 표 갱신 |
| `NEGATIVE_STOCK` | 03 | ERP 재고 부족(순서 역전·ERP 수동 조정) | 대사 리포트 확인 |
| `MASTER_MISSING` | 03 | (장애 주입용) ERP 마스터 누락 재현 | 마스터 등록 후 재처리 |

## 4. 저장위치 매핑(MES → ERP, 가정)
| MES | ERP | 의미 |
|---|---|---|
| `OUTSIDE` | `EXT` | 외부(조립동). ERP 재고 계산에서 제외 |
| `F1-IN` | `1100` | 화성 투입 대기 |
| `F1-WIP` | `1200` | 화성 재공 |
| `FG-A` / `FG-B` / `FG-C` | `3100` / `3200` / `3300` | 완제품 등급별 |
| `SCRAP` | `9000` | 폐기 |

매핑은 가상 ERP(`ErpSimulator.LocationMap`)가 갖는다. IF-04 응답은 대사 편의를 위해 MES 코드로 돌려준다.

## 5. 흐름
```mermaid
sequenceDiagram
    participant ERP as 가상 ERP
    participant Sync as MES ErpWorkOrderSync
    participant MES as MES 유스케이스
    participant OB as 아웃박스(DB)
    participant D as 디스패처(27단계)
    Sync->>ERP: GET work-orders?cursor=n
    ERP-->>Sync: 오더 목록 + NextCursor
    Sync->>MES: ReceiveFromErp(신규/취소)
    Sync->>Sync: 커서 저장(IntegrationState)
    MES->>OB: 업무 변경 + 메시지(같은 트랜잭션)
    D->>OB: Pending 순서대로
    D->>ERP: POST production-reports / inventory-movements
    ERP-->>D: 200 ACCEPTED·DUPLICATE·STALE / 422 REJECTED / 503
```

## 6. 가상 ERP 관리 API(데모·테스트 전용)
| 경로 | 용도 |
|---|---|
| `POST /erp/v1/_admin/work-orders` | 생산오더 발행 |
| `POST /erp/v1/_admin/work-orders/{no}/cancel` | 취소(실적이 있으면 409) |
| `POST /erp/v1/_admin/faults` | 장애 주입 `{failNext, down, latencyMs, rejectNextMovements}` |
| `POST /erp/v1/_admin/stock-adjust` | ERP 담당자 수동 조정(대사 차이 재현) |
| `GET /erp/v1/_admin/messages` | 수신 로그(ERP 모니터 화면) |

인증: 가상 ERP 는 인증이 없다(데모용, 시크릿 없이 실행). 운영이라면 mTLS 또는 클라이언트 자격 증명 + 허용 IP — 범위 밖, report 에 기록.

## 6-1. 아웃박스 디스패처와 실패 큐(27단계)
코드: `Mes.Application/Integration/OutboxDispatcher.cs`, `OutboxAdminService.cs`, `StockReconciliationService.cs`.

| 상황 | 처리 |
|---|---|
| 대상 | `Pending`/`Failed` 이고 `NextAttemptAt ≤ now`, `Seq`(DB 순번 = 생성 순) 순서, 한 회차 최대 100건 |
| 순서 그룹 | 재고 이동은 `OrderingKey = INV:{품목}`. 그룹의 **가장 오래된 미완료 메시지만** 보낸다. 앞 메시지가 재시도 대기·실패 큐면 뒤는 막힌다(head-of-line). 실적 보고는 누적 스냅샷이라 그룹 없음 |
| 일시 장애 | `Attempts+1`, `Failed`, 다음 시도 = 10s·2^(n−1)(상한 10분) × 결정적 지터 ±20%. 누적 재시도가 약 24시간(`MinRetryWindow`, 횟수로 약 150회)을 넘으면 실패 큐(35단계 변경 — 처음엔 10회 ≈ 51분이라 짧은 ERP 점검에도 실패 큐가 쌓였음). ERP 가 죽었으면 **그 회차는 중단**(남은 메시지도 실패할 것이므로) |
| 업무 거절·계약 위반 4xx | 바로 실패 큐(`DeadLetter`) + `AckErrorCode`. 같은 그룹 뒤 메시지는 막힘 |
| ACCEPTED·DUPLICATE·STALE | `Sent`. 메시지마다 저장 → 보낸 직후 죽어도 다음 회차에 `DUPLICATE` 로 끝남 |
| 실적 반영 후 | 작업지시가 아직 `Completed` 이고 수량이 보고값과 같으면 **자동 마감**(감사 actor `system.outbox`). 재개·수정됐으면 마감 안 함 |

실패 큐 운영(권한 `ManageIntegration`, 사유 필수, 감사 기록):
- **Requeue**: 원인(예: ERP 마스터)을 고친 뒤 같은 MessageId 로 다시 보냄. 가상 ERP 는 거절을 기억하지 않으므로 다시 평가된다.
- **Resolve**: 보내지 않고 닫음(ERP 에서 직접 조정한 경우). 같은 그룹 뒤 메시지가 풀린다.
- 목록 화면은 막힌 메시지에 `BlockedBy`(막은 실패 큐 메시지 Id)를 보여 준다. `StatsAsync` = 상태별 건수 + 가장 오래된 미전송 나이(32단계 지표).

전제: 디스패처는 한 인스턴스. 여러 인스턴스로 늘리면 행 점유(MSSQL `UPDLOCK, READPAST`)가 필요 — 후속 과제.

## 6-2. 일일 재고 대사(IF-04)
`설명 안 되는 차이 = MES − (ERP + 전송 중)`, 전송 중 = 미완료(대기·재시도·실패 큐) 재고 이동의 효과. `OUTSIDE` 제외.

| 상태 | 뜻 | 조치 |
|---|---|---|
| `OK` | MES = ERP | — |
| `IN_FLIGHT` | 차이가 전부 미전송 메시지로 설명됨 | 기다리거나 실패 큐 처리 |
| `MISMATCH` | 한쪽만 바뀜(ERP 수기 조정 등) | 조사 → ERP 조정 또는 MES 재고 보정 |

결과는 `StockReconciliationLine` 테이블에 남고(추세), 마크다운 표로도 렌더링된다. ERP 장애면 아무것도 저장하지 않는다.

## 7. 테스트
`tests/Mes.Erp.Tests/ErpMockTests.cs` — 가상 ERP 를 TestServer 로 띄우고 MES 의 실제 `HttpErpClient` 로 호출:
멱등·STALE·업무 거절·음수 재고·저장위치 매핑·일시 장애 구분·실적 있는 오더 취소 금지·커서 동기화(신규/취소/실패 기록).

`tests/Mes.Erp.Tests/OutboxTests.cs`(27단계) — 정상 흐름 + 대사 OK + 자동 마감, ERP 다운 → 백오프 → 복구 후 순서 보존, 순서 그룹 막힘 중 다른 그룹 진행, 업무 거절 → 실패 큐 + 뒤 메시지 막힘 + 대사 IN_FLIGHT → Requeue, ERP 수기 조정 + Resolve, 재시도 한도, 백오프 범위·결정성, 재개된 작업지시 마감 안 함, 전송 후 크래시 → DUPLICATE, ERP 수기 조정 → MISMATCH, 4xx 계약 위반 해석.

## Spring ERP 연결과 IF-05 출하

`Mes__Erp__BaseUrl`은 ERP 루트 주소(끝에 / 포함), `Mes__Erp__ApiKey`는 ERP의
`MES_API_KEY`와 동일하게 설정한다. 운영에서는 TLS를 사용한다. 로컬 가상 ERP는 IF-01~04만 제공한다.

ManageIntegration 권한으로 다음 순서대로 처리한다.

1. `GET /api/v1/erp/shipment-orders?cursor=0`으로 ERP 변경분을 읽고 nextCursor로 이어간다.
2. 등급 판정이 끝난 셀을 스캔한다. `POST /api/v1/erp/shipment-orders/{shipmentNo}/ship` 본문은
   `{"cellId":"CF1261201000001"}` 형태다. 출하 직전 ERP 단건 조회로 주문 상태와 기출하 수량을 확인한다.
3. 품목과 등급이 맞는 완제품만 Shipped로 전환하고 셀 이력, 재고 차감, Ship 아웃박스를 함께 저장한다.
   posted=true는 MES 저장 완료다. ERP 수신은 아웃박스에서 확인한다. 동일 지시의 같은 셀 재스캔은 posted=false다.
4. 같은 출하지시의 다음 셀은 ERP가 앞 순번을 반영한 뒤 스캔한다. 원격 마감과 경합하면 실패 큐에서
   현물과 양쪽 원장을 확인한다. 단순 재전송으로 출하를 취소할 수 없다.

타임아웃은 자동 재시도한다. 응답 ID나 상태 불일치는 INVALID_ACK로 실패 큐에 둔다.
`GET /api/v1/erp/outbox?status=DeadLetter`로 확인하고 원인 수정 후
`POST /api/v1/erp/outbox/{id}/requeue`에 `{"reason":"저장위치 매핑 수정"}`처럼 사유를 보낸다.
수동 반영한 건은 대사 후 resolve를 사용한다. 재처리 전후 `POST /api/v1/erp/reconciliation`으로 검증한다.
