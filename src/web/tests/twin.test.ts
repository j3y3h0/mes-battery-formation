import { describe, expect, it } from "vitest";
import {
  BUFFER, INCOMING, equipmentTone, frameStats, layoutLine, lerpPos, nextPixelRatio, placeTrays, shuffleSome, syntheticTrays, trayMoves, zoneOf,
} from "@/lib/twin";
import { applyEquipmentEvent } from "@/lib/realtime";
import type { EquipmentBoard, Twin, TwinTray } from "@/lib/types";

const eq = (id: string, type: string, state = "Idle"): EquipmentBoard => ({
  id, name: id, type, state, since: "2026-12-01T00:00:00Z", inState: "00:10:00", loadedRecipe: null, cycleCount: 0,
  activeAlarms: 0, downtimeNeedingReason: 0, communicationStale: false,
});
const LINE = [
  eq("CHG-02", "Charger"), eq("CHG-01", "Charger", "Running"), eq("CHG-03", "Charger"), eq("CHG-04", "Charger"),
  eq("AGR-01", "AgingRack"), eq("AGR-02", "AgingRack"), eq("OCV-01", "OcvIr"), eq("GRD-01", "Grader"), eq("DEG-EXT", "External"),
];
const tray = (trayId: string, location: string | null): TwinTray => ({
  trayId, location, cells: 32, inProcess: 0, onHold: 0, nextOperation: null, workOrderNo: null,
});

describe("디지털 트윈 배치", () => {
  const layout = layoutLine(LINE);

  it("공정 순서대로 왼쪽→오른쪽, 같은 공정은 ID 순 한 열, 외부 공정은 배치하지 않는다", () => {
    const x = (id: string) => layout.zones.get(id)!.x;
    expect(x(INCOMING)).toBeLessThan(x("CHG-01"));
    expect(x("CHG-01")).toBeLessThan(x("AGR-01"));
    expect(x("AGR-01")).toBeLessThan(x("OCV-01"));
    expect(x("OCV-01")).toBeLessThan(x("GRD-01"));
    expect(x("CHG-01")).toBe(x("CHG-04"));
    expect(layout.zones.get("CHG-01")!.z).toBeLessThan(layout.zones.get("CHG-02")!.z);
    expect(layout.zones.get("CHG-01")!.z + layout.zones.get("CHG-04")!.z).toBeCloseTo(0); // 열 가운데가 z=0
    expect(layout.zones.has("DEG-EXT")).toBe(false);
    expect([...layout.zones.values()].filter((z) => z.kind === "equipment")).toHaveLength(8);
  });

  it("배치 전은 입고, 모르는 위치(외부 공정)는 버퍼로 모은다", () => {
    expect(zoneOf(tray("T1", null), layout)).toBe(INCOMING);
    expect(zoneOf(tray("T1", "DEG-EXT"), layout)).toBe(BUFFER);
    expect(zoneOf(tray("T1", "AGR-01"), layout)).toBe("AGR-01");
  });

  it("트레이 자리는 구역 안, 겹치지 않고, 같은 데이터면 같은 자리", () => {
    const trays = Array.from({ length: 40 }, (_, i) => tray(`T${String(i).padStart(2, "0")}`, "AGR-01"));
    const pos = placeTrays(trays, layout);
    const z = layout.zones.get("AGR-01")!;
    for (const p of pos.values()) {
      expect(p.x).toBeGreaterThanOrEqual(z.x - z.w / 2);
      expect(p.x).toBeLessThanOrEqual(z.x + z.w / 2);
      expect(p.y).toBeGreaterThan(z.h);
    }
    expect(new Set([...pos.values()].map((p) => `${p.x}:${p.y}:${p.z}`)).size).toBe(40);
    expect(placeTrays([...trays].reverse(), layout)).toEqual(pos);
  });

  it("구역이 바뀐 트레이만 이동으로 잡는다(새로 생긴·사라진 트레이는 아님)", () => {
    const a: Twin = { at: "", equipment: LINE, trays: [tray("T1", null), tray("T2", "CHG-01"), tray("T3", "BUFFER")] };
    const b: Twin = { at: "", equipment: LINE, trays: [tray("T1", "CHG-02"), tray("T2", "CHG-01"), tray("T4", "AGR-01")] };
    expect(trayMoves(a, b, layout)).toEqual([{ trayId: "T1", from: INCOMING, to: "CHG-02" }]);
    expect(trayMoves(undefined, b, layout)).toEqual([]);
  });

  it("이동 애니메이션: 처음·끝은 정확히 출발·도착, 중간은 들어 올림, 줄인 동작이면 바로 도착", () => {
    const a = { x: 0, y: 0, z: 0, zone: "A" };
    const b = { x: 10, y: 1, z: 2, zone: "B" };
    expect(lerpPos(a, b, 0, false)).toEqual({ ...a, zone: "B" });
    expect(lerpPos(a, b, 1, false)).toEqual(b);
    const mid = lerpPos(a, b, 0.5, false);
    expect(mid.x).toBeCloseTo(5);
    expect(mid.y).toBeGreaterThan(1);
    expect(lerpPos(a, b, 0.3, true)).toEqual(b);
  });

  it("상태색은 현황판 상태 팔레트를 따르고 통신 확인은 심각", () => {
    expect(equipmentTone(eq("X", "Charger", "Running"))).toBe("good");
    expect(equipmentTone(eq("X", "Charger", "Alarm"))).toBe("critical");
    expect(equipmentTone({ ...eq("X", "Charger", "Running"), communicationStale: true })).toBe("serious");
  });

  it("기존 SignalR 이벤트로 설비 상태만 갱신한다", () => {
    const next = applyEquipmentEvent(LINE, { type: "equipmentStatusChanged", equipmentId: "CHG-02", state: "Alarm", since: "2026-12-01T01:00:00Z" });
    expect(next.find((e) => e.id === "CHG-02")!.state).toBe("Alarm");
    expect(next.find((e) => e.id === "CHG-01")).toBe(LINE.find((e) => e.id === "CHG-01"));
  });
});

describe("성능 측정 보조", () => {
  it("프레임 간격 → 평균 fps·느린 프레임, 표본이 적으면 내지 않는다", () => {
    expect(frameStats([16.7, 16.7])).toBeNull();
    const s = frameStats([...Array(19).fill(16), 40])!;
    expect(s.frames).toBe(20);
    expect(s.fps).toBeCloseTo(1000 / 17.2, 0);
    expect(s.p95Ms).toBe(16);
    expect(frameStats([...Array(18).fill(16), 40, 40])!.p95Ms).toBe(40);
  });

  it("적응형 해상도: 45fps 아래에서만 내리고 0.75 밑으로는 안 내린다", () => {
    expect(nextPixelRatio(2, 60)).toBe(2);
    expect(nextPixelRatio(2, 10)).toBe(1.5);
    expect(nextPixelRatio(1, 30)).toBe(0.75);
    expect(nextPixelRatio(0.75, 5)).toBe(0.75);
  });

  it("부하 시험 트레이는 시드 고정, 실제 데이터와 구분되는 ID, 일부만 옮긴다", () => {
    const a = syntheticTrays(48, LINE);
    expect(a).toEqual(syntheticTrays(48, LINE));
    expect(a).toHaveLength(48);
    expect(a.every((t) => t.trayId.startsWith("SIM-"))).toBe(true);
    expect(new Set(a.map((t) => t.location)).size).toBeGreaterThan(5);
    expect(a.some((t) => t.location === "DEG-EXT")).toBe(false);
    const moved = shuffleSome(a, LINE, 1).filter((t, i) => t.location !== a[i].location);
    expect(moved.length).toBeGreaterThan(0);
    expect(moved.length).toBeLessThan(a.length / 2);
  });
});
