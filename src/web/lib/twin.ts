/**
 * 디지털 트윈(B-5) 순수 계산: 라인 배치, 트레이 자리, 이동 감지, 프레임 통계, 부하 시험용 가상 트레이.
 * 3D(three.js)와 2D(SVG)가 같은 배치를 쓴다 — 두 화면이 서로 다른 위치를 보여 주지 않게.
 * 좌표: x = 공정 흐름(왼→오), z = 같은 공정 설비 줄, y = 높이. 단위는 임의(1 ≈ 1 m 감각).
 */
import type { EquipmentBoard, Twin, TwinTray } from "./types";
import { stateMeta, type Tone } from "./equipment";

/** 화성 라인 공정 순서. 외부 공정(디개싱 등)은 라인 밖이라 배치하지 않고 표에서만 보인다. */
export const FLOW = ["Charger", "AgingRack", "OcvIr", "Grader"] as const;
export const INCOMING = "INCOMING";
export const BUFFER = "BUFFER";

export type Box = { id: string; x: number; z: number; w: number; d: number; h: number };
export type Zone = Box & { label: string; kind: "equipment" | "zone"; type?: string };
export type Layout = { zones: Map<string, Zone>; bounds: { minX: number; maxX: number; minZ: number; maxZ: number } };
export type TrayPos = { x: number; y: number; z: number; zone: string };

const SIZE: Record<string, { w: number; d: number; h: number }> = {
  Charger: { w: 1.8, d: 1.2, h: 2.0 },
  AgingRack: { w: 2.6, d: 1.6, h: 2.6 },
  OcvIr: { w: 1.6, d: 1.2, h: 1.4 },
  Grader: { w: 1.8, d: 1.4, h: 1.4 },
};
const COL = 4.2; // 공정 사이 간격
const ROW = 2.6; // 같은 공정 설비 사이 간격

/** 설비 목록 → 배치. 같은 공정은 ID 순으로 한 열, 열 가운데를 z=0 에 맞춘다. 입고는 맨 앞, 버퍼는 라인 앞줄. */
export function layoutLine(equipment: readonly EquipmentBoard[]): Layout {
  const zones = new Map<string, Zone>();
  let maxRows = 1;
  FLOW.forEach((type, col) => {
    const list = equipment.filter((e) => e.type === type).sort((a, b) => a.id.localeCompare(b.id));
    maxRows = Math.max(maxRows, list.length);
    list.forEach((e, i) => {
      const s = SIZE[type];
      zones.set(e.id, { id: e.id, label: e.id, kind: "equipment", type, x: (col + 1) * COL, z: (i - (list.length - 1) / 2) * ROW, ...s });
    });
  });
  const half = ((maxRows - 1) / 2) * ROW;
  zones.set(INCOMING, { id: INCOMING, label: "입고", kind: "zone", x: 0, z: 0, w: 2.2, d: 2.2, h: 0.05 });
  zones.set(BUFFER, { id: BUFFER, label: "버퍼(공정 간 대기)", kind: "zone", x: ((FLOW.length + 1) * COL) / 2, z: half + ROW * 1.1, w: FLOW.length * COL, d: 1.6, h: 0.05 });
  const all = [...zones.values()];
  return {
    zones,
    bounds: {
      minX: Math.min(...all.map((b) => b.x - b.w / 2)), maxX: Math.max(...all.map((b) => b.x + b.w / 2)),
      minZ: Math.min(...all.map((b) => b.z - b.d / 2)), maxZ: Math.max(...all.map((b) => b.z + b.d / 2)),
    },
  };
}

/** 트레이가 있는 구역. 배치 전(null)은 입고, 배치에 없는 위치(외부 공정 등)는 버퍼로 모은다. */
export function zoneOf(t: Pick<TwinTray, "location">, layout: Layout): string {
  if (t.location === null) return INCOMING;
  return layout.zones.has(t.location) ? t.location : BUFFER;
}

/**
 * 트레이 자리. 구역 안에서 트레이 ID 순으로 격자에 놓고, 설비는 위에 쌓는다(에이징 랙은 수십 개).
 * ID 순이라 같은 데이터면 늘 같은 자리 — 다른 트레이가 들고 나도 나머지가 크게 흔들리지 않게 열 수를 구역 폭으로 고정.
 */
export function placeTrays(trays: readonly TwinTray[], layout: Layout): Map<string, TrayPos> {
  const byZone = new Map<string, TwinTray[]>();
  for (const t of trays) {
    const z = zoneOf(t, layout);
    byZone.set(z, [...(byZone.get(z) ?? []), t]);
  }
  const out = new Map<string, TrayPos>();
  for (const [zid, list] of byZone) {
    const zone = layout.zones.get(zid)!;
    const cols = Math.max(1, Math.floor(zone.w / 0.5));
    const rows = Math.max(1, Math.floor(zone.d / 0.5));
    [...list].sort((a, b) => a.trayId.localeCompare(b.trayId)).forEach((t, i) => {
      const layer = Math.floor(i / (cols * rows));
      const k = i % (cols * rows);
      const c = k % cols;
      const r = Math.floor(k / cols);
      out.set(t.trayId, {
        zone: zid,
        x: zone.x - zone.w / 2 + 0.25 + c * ((zone.w - 0.5) / Math.max(1, cols - 1)),
        z: zone.z - zone.d / 2 + 0.25 + r * ((zone.d - 0.5) / Math.max(1, rows - 1)),
        y: zone.h + 0.1 + layer * 0.22,
      });
    });
  }
  return out;
}

export type TrayMove = { trayId: string; from: string; to: string };

/** 이전 → 지금 사이에 구역이 바뀐 트레이(애니메이션·화면 낭독용). 새로 생기거나 사라진 트레이는 이동이 아님. */
export function trayMoves(prev: Twin | undefined, next: Twin, layout: Layout): TrayMove[] {
  if (!prev) return [];
  const before = new Map(prev.trays.map((t) => [t.trayId, zoneOf(t, layout)]));
  return next.trays
    .filter((t) => before.has(t.trayId) && before.get(t.trayId) !== zoneOf(t, layout))
    .map((t) => ({ trayId: t.trayId, from: before.get(t.trayId)!, to: zoneOf(t, layout) }));
}

export const zoneLabel = (id: string, layout: Layout) => layout.zones.get(id)?.label ?? id;

/** 이동 애니메이션 위치(0..1, 부드럽게 출발·도착). 줄인 동작 설정이면 바로 도착. */
export function lerpPos(a: TrayPos, b: TrayPos, t: number, reduced: boolean): TrayPos {
  if (reduced || t >= 1) return b;
  const k = t <= 0 ? 0 : t * t * (3 - 2 * t);
  const lift = Math.sin(Math.PI * k) * 0.8; // 지게차처럼 들어 올려 옮김
  return { zone: b.zone, x: a.x + (b.x - a.x) * k, y: a.y + (b.y - a.y) * k + lift, z: a.z + (b.z - a.z) * k };
}

/** 상태색: 현황판과 같은 상태 팔레트(globals.css). 색만으로 의미를 전하지 않도록 화면은 늘 라벨을 함께 둔다. */
export const TONE_HEX: Record<Tone, string> = {
  good: "#0aac23", warning: "#fbb315", serious: "#f18a59", critical: "#dc3c3d", neutral: "#9c9c9c",
};
export const equipmentTone = (e: EquipmentBoard): Tone => (e.communicationStale ? "serious" : stateMeta(e.state).tone);

/** 프레임 간격(ms) → 평균 fps 와 느린 프레임(95 백분위 간격). 처음 몇 프레임은 셰이더 컴파일이라 호출 쪽에서 버린다. */
export function frameStats(intervals: readonly number[]): { fps: number; p95Ms: number; frames: number } | null {
  if (intervals.length < 10) return null;
  const sorted = [...intervals].sort((a, b) => a - b);
  const mean = intervals.reduce((s, x) => s + x, 0) / intervals.length;
  const p95 = sorted[Math.min(sorted.length - 1, Math.ceil(0.95 * sorted.length) - 1)];
  return { fps: Math.round((1000 / mean) * 10) / 10, p95Ms: Math.round(p95 * 10) / 10, frames: intervals.length };
}

/** 적응형 해상도: 45fps 미만이면 픽셀 비율을 0.75배씩(최소 0.75), 올리지는 않는다(오르내림 반복 방지). */
export function nextPixelRatio(current: number, fps: number, floor = 0.75): number {
  if (fps >= 45 || current <= floor) return current;
  return Math.max(floor, Math.round(current * 0.75 * 100) / 100);
}

/**
 * 부하 시험용 가상 트레이 n 개(화면 성능 측정 전용, `?trays=n`). 실제 데이터가 아니므로 화면에 그렇게 표시한다.
 * 시드 고정 의사난수(mulberry32)라 같은 n 이면 같은 배치.
 */
export function syntheticTrays(n: number, equipment: readonly EquipmentBoard[], seed = 5): TwinTray[] {
  let a = seed >>> 0;
  const rnd = () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  const places: (string | null)[] = [null, BUFFER, ...equipment.filter((e) => (FLOW as readonly string[]).includes(e.type)).map((e) => e.id)];
  return Array.from({ length: Math.max(0, Math.min(500, Math.floor(n))) }, (_, i) => ({
    trayId: `SIM-${String(i + 1).padStart(3, "0")}`, location: places[Math.floor(rnd() * places.length)], cells: 32, inProcess: 0, onHold: 0,
    nextOperation: null, workOrderNo: null,
  }));
}

/** 부하 시험 트레이를 한 번에 몇 개씩 다른 구역으로 옮긴다(이동 애니메이션 부하). */
export function shuffleSome(trays: readonly TwinTray[], equipment: readonly EquipmentBoard[], step: number, count = 4): TwinTray[] {
  const places: (string | null)[] = [null, BUFFER, ...equipment.filter((e) => (FLOW as readonly string[]).includes(e.type)).map((e) => e.id)];
  return trays.map((t, i) => ((i + step) % Math.max(1, Math.floor(trays.length / count)) === 0
    ? { ...t, location: places[(places.indexOf(t.location) + 1 + step) % places.length] }
    : t));
}
