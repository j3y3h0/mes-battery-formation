# 아키텍처(ARCHITECTURE)

> **개인 프로젝트 / 가상 공장.** 실제 공장·회사 시스템이 아니다. 설비는 시뮬레이터(가상 PLC), ERP 는 가상 ERP 다.
> 결정의 이유는 [DECISIONS.md](DECISIONS.md)(ADR), 도메인 용어는 [DOMAIN.md](DOMAIN.md), 업무 문제는 [business/AS_IS.md](business/AS_IS.md).

## 1. C4 — 시스템 컨텍스트

```mermaid
flowchart TB
    op([작업자·반장<br/>현장 단말/웹])
    qa([품질·설비 엔지니어<br/>웹])
    it([IT 운영<br/>웹·지표·런북])
    ai([AI 클라이언트<br/>MCP — 조회 전용])
    plc[[화성 설비 PLC<br/>충방전기 4 · 에이징 랙 · OCV<br/>— 가상: Mes.Equipment.Simulator]]
    erp[[ERP<br/>생산오더·실적·재고<br/>— 가상: Mes.Erp.Mock]]
    mes[MES<br/>화성 공정 실행·추적·품질·설비 성능]

    op -- 스캔·사유 입력·알람 확인 --> mes
    qa -- 레시피 승인·SPC·역추적 --> mes
    it -- 헬스·지표·실패 큐 처리 --> mes
    ai -- 조회 도구 6개(읽기 전용 토큰) --> mes
    plc -- 상태·알람·결과·측정 파일<br/>Modbus TCP / OPC UA --> mes
    mes -- 시작 허가·결과 ACK --> plc
    erp -- 생산오더(IF-01, MES 가 pull) --> mes
    mes -- 실적·재고 이동(IF-02·03, 아웃박스) --> erp
```

## 2. C4 — 컨테이너

```mermaid
flowchart LR
    subgraph L1["설비(ISA-95 L1)"]
        sim[가상 PLC<br/>Mes.Equipment.Simulator<br/>Modbus :5021~ · OPC UA :4840]
    end
    subgraph L2["수집(L2, 라인 엣지 PC)"]
        col[수집기 EAP<br/>Mes.Collector<br/>폴링·핸드셰이크·디스크 버퍼]
    end
    subgraph L3["MES(L3, 공장 서버)"]
        api[MES API<br/>Mes.Api — ASP.NET Core 최소 API<br/>JWT · SignalR · /metrics]
        db[(MSSQL<br/>운영 DB<br/>SQLite: 테스트·데모)]
        web[웹 MES<br/>src/web — Next.js<br/>현황판·디지털 트윈·OEE·SPC·역추적·관리]
        term[현장 단말<br/>Mes.WinForms<br/>스캔 한 번 = 작업 하나]
        mcp[MCP 서버<br/>Mes.Mcp — stdio<br/>조회 도구 6개]
    end
    llm([AI 클라이언트])
    subgraph L4["ERP(L4)"]
        erp[가상 ERP<br/>Mes.Erp.Mock]
    end

    sim <-- "Modbus TCP / OPC UA" --> col
    col -- "HTTPS JSON<br/>(서비스 계정, 멱등 키)" --> api
    api <--> db
    web -- "REST + SignalR" --> api
    term -- "REST(15초 조회)" --> api
    api -- "아웃박스 디스패처" --> erp
    api -- "IF-01 pull + 커서" --> erp
    llm -- "MCP(stdio)" --> mcp
    mcp -- "REST GET 만<br/>(scope mes.read)" --> api
```

| 컨테이너 | 기술 | 배포 단위 | 상태 |
|---|---|---|---|
| 가상 PLC | .NET 8 콘솔, Modbus 직접 구현, OPC UA(격리 프로젝트) | 개발·데모용 | 시드 결정적 |
| 수집기 | .NET 8 콘솔(Worker) | 라인당 1(엣지 PC) | 디스크 버퍼(파일 1개 = 이벤트 1개) |
| MES API | ASP.NET Core 8, EF Core 8 | 공장 서버(1 인스턴스 전제 — 디스패처) | DB |
| DB | MSSQL 2022(운영), SQLite(테스트·데모) | 공장 서버 | 측정 원본 파티션(월) |
| 웹 | Next.js 15, React 19, SVG 차트 직접 | API 와 같은 서버 또는 별도 | 상태 없음(토큰 sessionStorage) |
| 현장 단말 | WinForms(.NET 8), Presenter 는 net8.0 라이브러리 | 설비 앞 PC 30대 | 상태 없음(오프라인 큐 없음) |
| 가상 ERP | ASP.NET Core 최소 API | 개발·데모용 | 메모리 |
| MCP 서버(B-3) | .NET 8 콘솔, ModelContextProtocol.Core, stdio | 사용자 PC(AI 클라이언트가 실행) | 상태 없음 — DB 를 보지 않고 API 를 GET 으로만 호출 |
| APS(B-2) | 라이브러리 `Mes.Aps`(Google OR-Tools CP-SAT), API 프로세스 안 | MES API 와 함께 | 상태 없음 — 제안만, 저장·상태 변경 없음 |

## 3. C4 — 컴포넌트(백엔드)

```mermaid
flowchart TB
    subgraph Api[Mes.Api]
        ep[Endpoints<br/>MapGroup + RequirePermission]
        sec[Security<br/>JWT·권한 표 정책]
        obs[Observability<br/>요청 지표·로그·/metrics]
        rt[Realtime<br/>SignalR Hub]
    end
    subgraph App[Mes.Application]
        uc[유스케이스 서비스<br/>Tracking·WorkOrders·Downtime·Alarms·Spc·Inventory·Terminals·Twin]
        integ[Integration<br/>OutboxWriter·Dispatcher·ERP 동기화·재고 대사]
        rep[Reporting·Monitoring·Insights<br/>Maintenance(정비 권고)·Planning(APS 입력)]
        abs[Abstractions<br/>IMesDbContext·IClock·IIdGenerator]
    end
    subgraph Dom[Mes.Domain — 외부 의존 0]
        agg[집계·규칙<br/>Cell 이력·Tray·WorkOrder·Recipe 인터록·Grading·Downtime·OEE·SPC·공정능력·Alarm·Inventory·탐지기(EWMA·CUSUM·MEWMA)]
    end
    subgraph Infra[Mes.Infrastructure]
        ef[MesDbContext<br/>EF Core·마이그레이션·요약 투영]
        sp[MSSQL 전용<br/>SP 집계·SqlBulkCopy]
        erpc[ERP HTTP 클라이언트]
        seed[Seed·Demo]
    end
    contracts[Mes.Contracts<br/>설비 이벤트·단말 DTO·수집기 하트비트]
    aps[Mes.Aps<br/>CP-SAT 배정 솔버]
    mcpc[Mes.Mcp<br/>MCP 도구 → REST GET]

    ep --> uc & integ & rep
    uc --> agg
    integ --> agg
    uc --> abs
    ef -. 구현 .-> abs
    sp -. 구현 .-> rep
    erpc -. 구현 .-> integ
    ep --> contracts
    ep --> aps
    aps --> agg
    mcpc -. HTTP GET .-> ep
```

의존 방향은 **Api → Application → Domain**, Infrastructure 는 Application 의 추상화를 구현한다. 아키텍처 테스트(`tests/Mes.Architecture.Tests`)가 강제하는 것:
- Domain·Application·BusinessCase·Terminal.Presentation·Simulator·Aps·Mcp 소스에 `DateTime.Now`·`new Random`·`Guid.NewGuid` 금지(IClock·IRandom·IIdGenerator 주입) — 테스트가 결정적.
- 코어 프로젝트가 설비 프로토콜(`Mes.Equipment.*`, `Opc.Ua`)·수집기를 참조하지 않음 — OPC UA 스택(GPL-2.0 Core) 격리.
- 순수 라이브러리에 WinForms/WPF 참조 금지.
- MCP 서버는 DB 를 직접 보지 않고, GET 외 HTTP 요청을 만들지 않음(B-3).
- 런북이 가리키는 테스트 이름이 실제로 존재, 문서 안 링크가 모두 실제 파일을 가리킴.

## 4. ISA-95 매핑

| ISA-95 레벨 | 이 프로젝트 | 주기 | 비고 |
|---|---|---|---|
| L4 업무 계획·물류 | 가상 ERP: 생산오더, 실적, 재고 | 시간~일 | IF-01~04, [ERP_INTERFACE.md](ERP_INTERFACE.md) |
| **L3 제조 운영(MES)** | 작업지시, 트레이·셀 추적, 레시피 관리·인터록, 그레이딩, 비가동·OEE, SPC·공정능력·홀드, 알람 관리, 정비 권고(예지보전), 충방전기 배정 제안(APS), 재고(WIP), 단말 배포 | 분~시간 | 이 저장소의 중심 |
| L2 감시·제어 | 수집기(EAP): 폴링, 이벤트 번역, 시작 허가 중계, 결과 ACK | 초 | 레거시 EAP 하드코딩 → 설정 기반 태그 매핑 |
| L1 감지·조작 | PLC 레지스터·이벤트 링버퍼(가상) | 밀리초~초 | [PLC_MAP.md](PLC_MAP.md) |
| L0 물리 공정 | 충방전·에이징·OCV(시뮬레이션) | — | [business/FACTORY.md](business/FACTORY.md) |

ISA-95 Part 3 활동 모델 기준으로 보면: 생산 실행(작업지시·추적), 생산 자원(설비 상태·OEE), 품질 운영(그레이딩·SPC·홀드), 재고 운영(WIP 원장)·설비 정비(정비 권고)가 L3 안에 있다. 생산 상세 스케줄링은 충방전기 배정 **제안**까지만(B-2, [APS.md](APS.md)) — 반장이 승인하고 트랙인은 사람이 한다.

## 5. 데이터 흐름

### 5.1 트레이 화성 시작(인터록)과 결과 수신(핸드셰이크)

```mermaid
sequenceDiagram
    participant PLC as 충방전기 PLC
    participant C as 수집기
    participant M as MES API
    participant DB as DB
    PLC->>C: START_REQUEST=1(폴링으로 감지) + TRAY_ID·RECIPE_NO/VER·SP_* 읽기
    C->>M: POST equipment/start-permit
    M->>DB: 트레이·셀 상태, 작업지시, 승인 레시피 확인(RecipeInterlock — 모든 위반 반환)
    alt 허가
        M-->>C: 허가
        C->>PLC: START_PERMIT=1
    else 거부(404·422)
        M-->>C: 거부 + 위반 코드
        C->>PLC: START_PERMIT=2(트레이 반송)
    else MES 무응답
        Note over C,PLC: 아무것도 쓰지 않음 → 설비 대기(인터록 우회 금지)
    end
    PLC->>C: 사이클 완료 + 결과 32슬롯(링버퍼 seq)
    C->>C: 디스크 버퍼에 기록(원자적 rename)
    C->>PLC: RESULT_ACK=사이클 번호(MES 또는 디스크 버퍼가 받은 뒤에만, FC16 두 워드)
    C->>M: POST equipment/events(멱등 키 = 설비:종류:seq:설비시각)
    M->>DB: 셀 이력 추가 + 요약 투영 + 아웃박스(같은 트랜잭션)
    M-->>C: 처리/중복(둘 다 성공 처리)
```

### 5.2 측정 원본(곡선)

트레이당 약 69,000 포인트는 레지스터가 아니라 **결과 파일**로 받는다. 수집기가 스트리밍으로 읽어 `equipment/measurements` 로 보내고, MES 는 슬롯 → 그 시각 트레이 적재 이력으로 셀을 찾는다. MSSQL 은 SqlBulkCopy(22단계 실측: 장애 후 하루치 따라잡기 10분 → 77초), 원본은 월 파티션(보관 정책), 그레이딩 입력은 셀별 요약. [perf/MEASUREMENT_INGEST.md](perf/MEASUREMENT_INGEST.md)

### 5.3 ERP 연동

```mermaid
sequenceDiagram
    participant U as 유스케이스
    participant DB as DB
    participant D as 아웃박스 디스패처
    participant E as ERP
    U->>DB: 업무 변경 + OutboxMessage(같은 SaveChanges)
    loop 주기
        D->>DB: 품목별 순서 그룹의 맨 앞 메시지(Pending/재시도 시각 지남)
        D->>E: POST(MessageId = 멱등 키)
        alt ACCEPTED / DUPLICATE / STALE
            D->>DB: Sent
        else 업무 거절(4xx, REJECTED)
            D->>DB: DeadLetter → 그 품목 그룹만 막힘, 사람 처리(재전송/해결)
        else 일시 장애(5xx·타임아웃)
            D->>DB: 지수 백오프(10초~10분, ±20 %) — 누적 24h 창 안에서는 실패 큐로 보내지 않음
        end
    end
    Note over D,E: IF-01 생산오더는 반대로 MES 가 커서로 pull<br/>IF-04 재고 대사: MES − (ERP + 전송 중) ≠ 0 만 불일치
```

### 5.4 화면·단말

- 웹: REST 로 조회, SignalR(`/hubs/shopfloor`)로 설비 상태·알람·생산·사유 요청 푸시. 디지털 트윈(`/twin`, B-5)은 같은 이벤트로 설비를 갱신하고 트레이 위치는 이벤트 수신 시 재조회([TWIN.md](TWIN.md)). 권한은 `/auth/me` 가 내려주는 권한 목록으로 메뉴를 그린다(같은 RolePermissions 표).
- AI 클라이언트: MCP 서버가 읽기 전용 토큰(scope `mes.read`, API 가 GET 외 403)으로 REST 를 부르고, 답의 숫자는 근거 검사(`InsightGuard`)를 거친다([MCP.md](MCP.md)).
- 수집기: 30 s 마다 하트비트(버퍼 대기·실패 큐) → `ops/collectors`·Prometheus([PREDICTIVE.md](PREDICTIVE.md) §6).
- 단말: 시작 시 버전 확인(익명) → 사원증 로그인 → 체크인(원격 설정) → 15초 주기 조회. 스캔마다 ScanId(멱등), 통신 실패 시 같은 ScanId 로 재전송.

## 6. 배포

```mermaid
flowchart LR
    subgraph Line["라인(엣지)"]
        plc1[PLC ×N]
        edge[엣지 PC<br/>수집기 + 디스크 버퍼]
        t[단말 PC ×30<br/>WinForms]
    end
    subgraph Server["공장 서버(온프레미스)"]
        api[MES API<br/>Windows Service 또는 컨테이너]
        webs[웹(Next.js)]
        sql[(MSSQL)]
        prom[Prometheus 스크레이퍼<br/>— 선택]
    end
    erp[ERP]
    plc1 --- edge
    edge -- HTTPS --> api
    t -- HTTPS --> api
    webs --> api
    api --- sql
    prom -. /metrics .-> api
    api <--> erp
```

| 항목 | 지금 | 운영이라면 |
|---|---|---|
| 데모 | `scripts/demo.sh`(로컬) 또는 `docker compose up`(백엔드 컨테이너 + 웹 컨테이너), [DEMO.md](DEMO.md) | — |
| CI | GitHub Actions: 백엔드·MSSQL·웹·windows 단말 캡처, 시크릿 없음([.github/workflows/ci.yml](../.github/workflows/ci.yml)) | 릴리스 잡(서명된 단말 패키지)은 미구현 |
| DB 마이그레이션 | EF 마이그레이션(MSSQL), 파티션은 운영 스크립트 분리 | 배포 전 스크립트 생성·DBA 검토 |
| 인증 | 데모 로그인(계정 선택) + 서명키 환경변수 | 사내 IdP(OIDC), `Mes:Auth:DemoLogin=false` |
| 단말 배포 | 버전 카탈로그·단계 배포 링·회수(31단계) | 업데이트 런처 → MSIX + 코드 서명(설계만) |
| 관측 | Serilog(JSON 선택), /metrics, /api/v1/ops/health, 런북 | 알림 규칙은 [ops/OBSERVABILITY.md](ops/OBSERVABILITY.md) 기준 |
| 확장 한계 | 디스패처 1 인스턴스, 지표는 15분 창 메모리 계산 | 행 점유(UPDLOCK/READPAST), DB 집계 |

## 7. 품질 속성과 대응

| 속성 | 위험 | 대응 | 근거 |
|---|---|---|---|
| 데이터 유실 0 | 수집기·MES·네트워크 장애 | 디스크 버퍼 + ACK 후 덮어쓰기 + 멱등 키 | ADR-003, `ReliabilityTests` |
| 인터록 우회 0 | MES 장애 시 설비가 그냥 시작 | 무응답이면 아무것도 안 씀(설비 대기) | ADR-004 |
| ERP 장애 격리 | ERP 가 MES 를 멈춤 | 아웃박스·품목별 순서·실패 큐, ready 체크에서 ERP 제외 | ADR-005, ADR-014 |
| 추적 정확성 | 트레이 재사용으로 매핑 덮어씀 | 셀 이력 append-only, 적재 이력 언로드 시각만 기록 | ADR-010 |
| 규칙 일관성 | 규칙이 SP·화면·단말에 흩어짐(레거시) | 도메인 한 곳, SP 는 같은 결과를 내는 복제본(테스트) | ADR-009 |
| 테스트 가능성 | 시간·난수 의존 | IClock·IRandom·IIdGenerator, 아키텍처 테스트 | ADR-001 |
| 알람 홍수 방지 | 예지보전 권고가 알람을 늘림 | 권고는 알람 표에 넣지 않고 저장 안 함, 설비당 24 h 묶음 | [PREDICTIVE.md](PREDICTIVE.md) §5, `PredictiveMaintenanceTests` |
| AI 쓰기 차단 | 언어 모델이 홀드·작업지시를 바꿈 | 읽기 전용 scope(GET 외 403) + 도구 전부 readOnly + 아키텍처 테스트 | [MCP.md](MCP.md), `McpServerTests` |
