import type { Dashboard, EquipmentBoard } from "./types";

/** SignalR 이벤트(docs/API.md) → 현황판 상태 갱신. 순수 함수라 단위 테스트 대상. */
export type RealtimeEvent =
  | { type: "equipmentStatusChanged"; equipmentId: string; state: string; since: string }
  | { type: "alarmRaised"; equipmentId: string; code: string; severity: string }
  | { type: "productionUpdated"; equipmentId: string; total: number; good: number }
  | { type: "downtimeReasonRequested"; equipmentId: string; downtimeId: string; dueAt: string };

export function applyRealtime(d: Dashboard, e: RealtimeEvent): Dashboard {
  const equipment = applyEquipmentEvent(d.equipment, e);
  switch (e.type) {
    case "alarmRaised":
      return { ...d, equipment, openAlarms: d.openAlarms + 1 };
    case "downtimeReasonRequested":
      return { ...d, equipment, downtimeNeedingReason: d.downtimeNeedingReason + 1 };
    default:
      return { ...d, equipment };
  }
}

/** 설비 카드 목록만 갱신(현황판·디지털 트윈 공용). */
export function applyEquipmentEvent(list: EquipmentBoard[], e: RealtimeEvent): EquipmentBoard[] {
  const upd = (f: (x: EquipmentBoard) => EquipmentBoard) => list.map((x) => (x.id === e.equipmentId ? f(x) : x));
  switch (e.type) {
    case "equipmentStatusChanged":
      return upd((x) => ({ ...x, state: e.state, since: e.since, inState: "00:00:00", communicationStale: false }));
    case "alarmRaised":
      return upd((x) => ({ ...x, activeAlarms: x.activeAlarms + 1 }));
    case "productionUpdated":
      return upd((x) => ({ ...x, cycleCount: x.cycleCount + 1 }));
    case "downtimeReasonRequested":
      return upd((x) => ({ ...x, downtimeNeedingReason: x.downtimeNeedingReason + 1 }));
  }
}

/** 실시간 연결. 끊기면 자동 재연결, 재연결되면 전체 조회로 다시 맞춘다(놓친 이벤트 보정). */
export async function connectShopfloor(base: string, token: string, onEvent: (e: RealtimeEvent) => void,
  onStatus: (s: "connected" | "reconnecting" | "disconnected") => void, onResync: () => void) {
  const signalR = await import("@microsoft/signalr");
  const conn = new signalR.HubConnectionBuilder()
    .withUrl(`${base}/hubs/shopfloor`, { accessTokenFactory: () => token })
    .withAutomaticReconnect()
    .configureLogging(signalR.LogLevel.Warning)
    .build();
  for (const t of ["equipmentStatusChanged", "alarmRaised", "productionUpdated", "downtimeReasonRequested"] as const)
    conn.on(t, (p: Record<string, unknown>) => onEvent({ type: t, ...p } as RealtimeEvent));
  conn.onreconnecting(() => onStatus("reconnecting"));
  conn.onreconnected(() => {
    onStatus("connected");
    onResync();
  });
  conn.onclose(() => onStatus("disconnected"));
  try {
    await conn.start();
    onStatus("connected");
  } catch {
    onStatus("disconnected");
  }
  return () => void conn.stop();
}
