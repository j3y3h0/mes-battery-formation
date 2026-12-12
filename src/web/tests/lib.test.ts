import { describe, expect, it } from "vitest";
import { kst, minutesLabel, pct, timeSpanMinutes, measure } from "@/lib/format";
import { stateMeta, workOrderLabel } from "@/lib/equipment";
import { MENU, can, visibleMenu } from "@/lib/menu";
import { capabilityTone, histDomain, niceTicks, paretoRows, scale, spcDomain } from "@/lib/chart";
import { applyRealtime } from "@/lib/realtime";
import type { Dashboard } from "@/lib/types";

describe("format", () => {
  it("UTC 를 KST 로 표시한다(날짜 넘어감 포함)", () => {
    expect(kst("2026-12-01T15:30:00Z")).toBe("12-02 00:30");
    expect(kst("2026-12-01T00:05:00+00:00", false)).toBe("09:05");
    expect(kst(null)).toBe("-");
  });
  it("분을 사람이 읽는 길이로", () => {
    expect(minutesLabel(45)).toBe("45분");
    expect(minutesLabel(135)).toBe("2시간 15분");
    expect(minutesLabel(60 * 27)).toBe("1일 3시간");
    expect(minutesLabel(-1)).toBe("-");
  });
  it(".NET TimeSpan 문자열을 분으로", () => {
    expect(timeSpanMinutes("00:12:00")).toBe(12);
    expect(timeSpanMinutes("1.02:03:30.1234")).toBeCloseTo(26 * 60 + 3.5);
    expect(Number.isNaN(timeSpanMinutes("x"))).toBe(true);
  });
  it("비율", () => expect(pct(0.8512)).toBe("85.1%"));
});

describe("상태 표시", () => {
  it("상태마다 아이콘+글자가 있고 모르는 상태도 깨지지 않는다", () => {
    for (const s of ["Running", "Idle", "Completed", "Alarm", "Maintenance", "Offline"]) {
      const m = stateMeta(s);
      expect(m.label).not.toBe(s);
      expect(m.icon.length).toBeGreaterThan(0);
    }
    expect(stateMeta("Alarm").tone).toBe("critical");
    expect(stateMeta("Weird")).toEqual({ label: "Weird", tone: "neutral", icon: "?" });
    expect(workOrderLabel("InProgress")).toBe("진행");
  });
});

describe("메뉴 권한", () => {
  it("서버가 준 권한으로만 메뉴를 거른다", () => {
    const op = visibleMenu(["ViewDashboard", "ScanTray"]).map((m) => m.href);
    expect(op).not.toContain("/audit");
    expect(op).not.toContain("/erp");
    expect(op).not.toContain("/terminals");
    expect(visibleMenu(["ViewDashboard", "ViewAudit", "ManageIntegration", "ManageTerminals"])).toHaveLength(MENU.length);
    expect(can(undefined, "ViewAudit")).toBe(false);
  });
});

describe("차트 계산", () => {
  it("눈금은 깔끔한 간격", () => {
    expect(niceTicks(0, 1, 4)).toEqual([0, 0.25, 0.5, 0.75, 1]);
    expect(niceTicks(0.86, 0.97, 4)).toEqual([0.9, 0.95]);
    expect(niceTicks(5, 5)).toEqual([5]);
  });
  it("척도", () => {
    const x = scale(0, 10, 100, 200);
    expect(x(5)).toBe(150);
    expect(scale(3, 3, 0, 10)(3)).toBe(5);
  });
  it("SPC 범위는 점과 관리한계를 모두 담는다", () => {
    const [lo, hi] = spcDomain([0.9, 0.91], [0.95, 0.85, null]);
    expect(lo).toBeLessThan(0.85);
    expect(hi).toBeGreaterThan(0.95);
  });
  it("파레토는 큰 순 + 누적 100%", () => {
    const r = paretoRows([{ minutes: 10 }, { minutes: 30 }, { minutes: 60 }]);
    expect(r.map((x) => x.minutes)).toEqual([60, 30, 10]);
    expect(r[0].cumulative).toBeCloseTo(0.6);
    expect(r[2].cumulative).toBeCloseTo(1);
    expect(paretoRows([{ minutes: 0 }])[0].share).toBe(0);
  });
});

describe("실시간 반영", () => {
  const base: Dashboard = {
    at: "", wipCells: 0, onHoldCells: 0, openAlarms: 0, downtimeNeedingReason: 0, overdueDowntimeReasons: 0, outboxUnsent: 0, outboxDeadLetter: 0,
    equipment: [
      { id: "CHG-01", name: "", type: "Charger", state: "Idle", since: "a", inState: "01:00:00", loadedRecipe: null, cycleCount: 3, activeAlarms: 0, downtimeNeedingReason: 0, communicationStale: true },
      { id: "CHG-02", name: "", type: "Charger", state: "Running", since: "b", inState: "00:10:00", loadedRecipe: null, cycleCount: 0, activeAlarms: 0, downtimeNeedingReason: 0, communicationStale: false },
    ],
  };
  it("상태 변경은 그 설비만 바꾸고 경과 시간을 0으로", () => {
    const d = applyRealtime(base, { type: "equipmentStatusChanged", equipmentId: "CHG-01", state: "Running", since: "z" });
    expect(d.equipment[0]).toMatchObject({ state: "Running", since: "z", inState: "00:00:00", communicationStale: false });
    expect(d.equipment[1]).toBe(base.equipment[1]);
    expect(base.equipment[0].state).toBe("Idle"); // 불변
  });
  it("알람·사유 요청·생산은 카운터를 올린다", () => {
    let d = applyRealtime(base, { type: "alarmRaised", equipmentId: "CHG-02", code: "X", severity: "Critical" });
    d = applyRealtime(d, { type: "downtimeReasonRequested", equipmentId: "CHG-02", downtimeId: "1", dueAt: "" });
    d = applyRealtime(d, { type: "productionUpdated", equipmentId: "CHG-01", total: 1, good: 1 });
    expect([d.openAlarms, d.downtimeNeedingReason, d.equipment[1].activeAlarms, d.equipment[0].cycleCount]).toEqual([1, 1, 1, 4]);
  });
});

describe("measure(A-2 데모 녹화에서 발견: 역추적 측정값이 부동소수 그대로 55.700999958278146Ah 로 표시)", () => {
  it("자릿수를 고정하고 값이 없으면 '-'", () => {
    expect(measure(55.700999958278146, 2)).toBe("55.70");
    expect(measure(3.6983440167817956, 4)).toBe("3.6983");
    expect(measure(null, 2)).toBe("-");
    expect(measure(undefined, 3)).toBe("-");
    expect(measure(Number.NaN, 3)).toBe("-");
  });
});

describe("공정능력", () => {
  it("Cpk 경계값은 높은 쪽 색에 포함된다", () => {
    expect(capabilityTone(1.33)).toBe("good");
    expect(capabilityTone(1.329)).toBe("warning");
    expect(capabilityTone(1.0)).toBe("warning");
    expect(capabilityTone(0.99)).toBe("critical");
    expect(capabilityTone(null)).toBeUndefined();
  });
  it("히스토그램 축은 구간과 규격선을 모두 담는다", () => {
    const [lo, hi] = histDomain([{ lower: 0.85, upper: 0.9 }, { lower: 0.9, upper: 0.95 }], [null, 1.5]);
    expect(lo).toBeLessThan(0.85);
    expect(hi).toBeGreaterThan(1.5);
    expect(histDomain([], [])).toEqual([0, 1]);
  });
});
