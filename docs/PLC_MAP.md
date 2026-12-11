# 가상 PLC 레지스터 맵 (PLC_MAP)

> **개인 프로젝트 / 가상 공장.** 실제 설비 벤더의 맵이 아니라, 이 프로젝트의 가상 설비(`Mes.Equipment.Simulator`)를 위해 설계한 맵입니다.
> 코드 기준: `src/backend/Mes.Equipment.Protocols/RegisterMap.cs` (이 문서와 1:1, 바뀌면 둘 다 고친다).

## 1. 연결

| 설비 | 종류 | 포트(기본 base 5020 + 오프셋) | 동시 처리 | Unit ID |
|---|---|---|---|---|
| CHG-01~04 | 충방전기 | 5021~5024 | 8 트레이(베이) | 1 |
| AGR-01/02 | 에이징 랙 | 5031, 5032 | 300 트레이 | 1 |
| OCV-01 | OCV/IR 측정기 | 5041 | 1 | 1 |
| GRD-01 | 그레이딩 분류기 | 5051 | 1 | 1 |

- 프로토콜: Modbus TCP, **홀딩 레지스터(FC03 읽기, FC06/FC16 쓰기)만** 사용. 16bit 부호 없음, 빅엔디안. 32bit 값은 **상위 워드 먼저**(2개 레지스터).
- 한 번에 읽을 수 있는 최대 125개(Modbus 규격) — 클라이언트가 자동 분할.
- 실행: `dotnet run --project src/backend/Mes.Equipment.Simulator -- --seed 42 --speed 60` (옵션은 `SimulatorArgs.cs`)

## 2. 레지스터 표

| 주소 | 이름 | R/W | 스케일/형식 | 설명 |
|---|---|---|---|---|
| 0 | STATE | R | enum | 0 대기, 1 가동, 2 완료(배출 대기), 3 알람, 4 정비 (`Mes.Domain.Monitoring.EquipmentState` 와 같은 값) |
| 1 | ALARM_CODE | R | 번호 | 0 없음. 번호→코드는 §4 |
| 2–3 | CYCLE_COUNTER | R | uint32 | 결과를 게시할 때마다 +1 |
| 4–5 | EVENT_SEQ | R | uint32 | 마지막 이벤트 번호(§3 링버퍼) |
| 6–7 | EQUIP_TIME_SEC | R | uint32 unix 초 | **설비 시계**(오차가 있을 수 있음 → 수집기가 보정) |
| 8 | EQUIP_TIME_MS | R | ms | |
| 10 | TRAY_ID | R | 번호 | 시작 허가를 요청 중인 트레이(`T0042` → 42) |
| 11 | START_REQUEST | R | 0/1 | 1 = 시작 허가 요청 중 |
| 12 | START_PERMIT | **W** | 1 허가 / 2 거부 | 수집기가 MES 인터록 결과를 쓴다 |
| 13 | RECIPE_NO | R | 번호 | 1 = RCP-FORM-P55 |
| 14 | RECIPE_VER | R | 정수 | 설비에 로드된 레시피 버전 |
| 15 | HEARTBEAT | R | 카운터 | 매 틱 +1 — 값이 멈추면 PLC 응답 없음 |
| 16–17 | RESULT_ACK | **W** | uint32 | 수집기가 읽어 간 CYCLE_COUNTER. **하위 워드(17) 쓰기 시점에 반영** → FC16 으로 두 워드를 한 번에 쓴다 |
| 18 | RESULT_TRAY | R | 번호 | 현재 게시된 결과의 트레이 |
| 20 | SP_CHG_CURR | R/W | A×100 | 충전 전류 설정값 |
| 21 | SP_CHG_CUTOFF | R/W | V×1000 | 충전 종지 전압 |
| 22 | SP_DCHG_CURR | R/W | A×100 | 방전 전류 |
| 23 | SP_DCHG_CUTOFF | R/W | V×1000 | 방전 종지 전압 |
| 24 | SP_CHAMBER_TEMP | R/W | ℃×10 | 챔버 온도 |
| 25 | SP_DURATION | R/W | 분 | 화성 시간 |
| 40 | LIVE_V | R | V×1000 | 대표 채널 전압(충방전기만) |
| 41 | LIVE_I | R | A×100 **int16** | 충전 +, 방전 − |
| 42 | LIVE_T | R | ℃×10 | 셀 온도 |
| 43 | OCCUPIED | R | 개 | 설비 안의 트레이 수 |
| 100–227 | RESULT[s] | R | 슬롯 s(1..32)마다 4워드 | `100 + (s−1)×4 + k` / k: 0 용량 Ah×100, 1 OCV0 V×10000, 2 OCV1 V×10000, 3 IR mΩ×1000 |
| 300–411 | EVENT_RING | R | 16칸 × 7워드 | §3 |

설비 종류별로 채우는 결과: 충방전기 = 용량·OCV0, OCV/IR = OCV1·IR, 에이징·그레이딩 = 없음(완료 이벤트만).

## 3. 이벤트 링버퍼 — 폴링이 놓치는 짧은 사건 잡기

폴링(예: 500ms)만으로는 그 사이에 지나간 "알람 → 해제"나 사이클 완료를 놓칠 수 있습니다. 그래서 PLC가 사건마다 링버퍼에 적고 **EVENT_SEQ** 를 올립니다.

- 칸 주소: `300 + ((seq − 1) mod 16) × 7`
- 칸 내용: `[seqHi, seqLo, type, tray, arg, timeHi, timeLo]`
  - type: 1 StateChanged(arg=새 상태), 2 TrayLoaded, 3 CycleCompleted(arg=사이클 하위 16bit), 4 AlarmRaised(arg=알람 번호), 5 AlarmCleared, 6 StartRequested
  - time: 설비 시계 unix 초
- PLC는 **칸 내용을 먼저 쓰고 EVENT_SEQ 를 나중에** 올립니다(반쯤 쓰인 칸을 읽지 않도록).
- 수집기: 마지막으로 처리한 seq 이후를 읽고, 칸의 seq 가 기대값과 다르면(16개 넘게 밀림) **이벤트 유실**로 보고 STATE 등 현재값으로 재동기화합니다(19·20단계).

## 4. 알람 번호

| 번호 | MES 알람 코드 | 설비 |
|---|---|---|
| 1 | CHG_OVERTEMP | 충방전기 |
| 2 | CHG_COOLING_FAIL | 충방전기 |
| 3 | CHG_CH_VOLT_DEV | 충방전기 |
| 4 | CHG_CH_CURR_DEV | 충방전기 |
| 5 | CHG_CONTACT_NG | 충방전기 |
| 6 | AGR_TEMP_DEV | 에이징 랙 |
| 7 | OCV_PROBE_NG | OCV/IR |
| 8 | GRD_JAM | 그레이더 |
| 9 | DOOR_OPEN | 공통(순간정지) |

## 5. 핸드셰이크

### 5.1 시작 허가(레시피 인터록, 충방전기)
```mermaid
sequenceDiagram
    participant PLC as 가상 PLC
    participant C as 수집기
    participant M as MES
    PLC->>PLC: 트레이 투입 → TRAY_ID=n, START_REQUEST=1, 이벤트 StartRequested
    C->>PLC: 폴링으로 START_REQUEST=1 감지, SP_* · RECIPE_NO/VER 읽기
    C->>M: POST start-permit(설비, 트레이, 레시피, 설정값)
    M-->>C: 허가/거부(위반 목록)
    C->>PLC: START_PERMIT = 1 또는 2
    PLC->>PLC: 1 → 가동 / 2 → 트레이 반송, 다음 트레이 요청
```
- 허가가 오지 않으면 PLC는 **기다립니다**(타임아웃으로 임의 시작하지 않음 — 인터록의 의미).

### 5.2 결과 게시와 ACK
1. 사이클이 끝나면 결과를 RESULT 영역에 쓰고 CYCLE_COUNTER +1, 이벤트 CycleCompleted.
2. 수집기가 결과를 읽어 MES로 보내고 **MES가 받았다고 응답한 뒤** RESULT_ACK 에 사이클 번호를 씁니다.
3. PLC는 ACK를 받아야 트레이를 배출하고 다음 결과를 게시합니다. → **ACK 전에는 결과를 덮어쓰지 않으므로 수집기가 죽어도 결과가 사라지지 않습니다**(대신 설비가 '완료' 상태로 멈춰 성능 손실로 보임).

## 6. 시뮬레이터 동작(가정값)

| 항목 | 값(가정) | 코드 |
|---|---|---|
| 셀 용량 | N(55.6, 0.4) Ah | `CellDistribution` |
| OCV0 | N(3.690, 0.006) V | |
| 자가방전 K | N(0.55, 0.15) mV/일, 미세단락 1%는 2~6 | |
| IR | N(0.92, 0.05) mΩ | |
| 용량 미달 불량 | 0.8% (≈51 Ah) | |
| 충방전 사이클 | 설정 화성 시간 360분 + 부대 30분 ± 3분 | `PlcOptions.Charger` |
| 고장률(충방전기) | 0.01 건/시간, 보전 도착 3~15분, 정비 10~60분 | |
| 순간정지 | 문 열림 20~100초 | |
| 측정 노이즈 | OCV 0.3 mV, IR 0.01 mΩ, 용량 0.02 Ah | |

- **결정성**: 모든 난수는 `SeededRandom(Derive(seed, 설비 ID))`, 셀 참값은 `Derive(seed, 트레이 ID)`. 내부 타이머(사이클 종료·고장·정비 종료)를 시각 순서대로 처리하므로 **틱 간격과 무관하게 같은 이벤트열**이 나옵니다(`PlantTests.같은_시드면_틱_간격과_무관하게_같은_이벤트열`, 4일 분량을 1분 틱과 17분 틱으로 비교).
- 고장 시각은 지수분포로 미리 뽑고, 알람 중에는 가동 중인 트레이의 남은 시간이 멈춥니다(복귀 후 이어서).
- 단순화: 충방전기 8베이를 '동시 8트레이'로, 32채널을 '트레이당 결과 32슬롯'으로 묶었습니다. 실시간 V/I/T는 가장 먼저 시작한 트레이의 대표 채널 하나만 냅니다(채널별 원시 곡선은 22단계 측정 배치로 다룸).
- 시나리오 훅: `--misconfig CHG-03`(충전 종지 4.25V → 인터록 거부 데모), `--skew CHG-02=90`(설비 시계 90초 빠름), `PlcOptions.IrDriftPerCycle`(IR 드리프트 → SPC 데모), `VirtualPlc.InjectFault`.
