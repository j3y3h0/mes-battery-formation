import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import { StatusBadge, StatTile, ErrorBox } from "@/components/ui";
import { OeeBars, ParetoBars, XbarChart } from "@/components/charts";
import { ApiError, api } from "@/lib/api";

afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

describe("UI 조각", () => {
  it("상태 배지는 색만이 아니라 글자로도 의미를 전달한다", () => {
    render(<StatusBadge tone="critical" icon="!" label="알람 정지" />);
    expect(screen.getByText("알람 정지")).toBeTruthy();
  });
  it("오류 상자는 상태·메시지·코드를 보여 준다", () => {
    render(<ErrorBox error={new ApiError(422, "wo_invalid_transition", "완료할 수 없습니다")} />);
    expect(screen.getByRole("alert").textContent).toContain("422");
    expect(screen.getByRole("alert").textContent).toContain("wo_invalid_transition");
  });
  it("KPI 타일", () => {
    render(<StatTile label="WIP" value={128} testId="t" />);
    expect(screen.getByTestId("t").textContent).toContain("128");
  });
});

describe("차트", () => {
  it("OEE 막대는 설비마다 값 라벨과 목표선을 그린다", () => {
    const row = { equipmentId: "CHG-01", shiftKey: "", from: "", to: "", plannedMinutes: 1, downtimeMinutes: 0, runMinutes: 1, total: 1, good: 1,
      availability: 1, performance: 0.8, quality: 1, oee: 0.8, warnings: [] };
    const { container } = render(<OeeBars rows={[row, { ...row, equipmentId: "CHG-02", oee: 0.5 }]} />);
    expect(container.querySelectorAll("path.bar")).toHaveLength(2);
    expect(container.textContent).toContain("80.0%");
    expect(container.textContent).toContain("목표 85%");
  });
  it("관리도는 이탈 점을 따로 표시하고 관리한계 이름을 붙인다", () => {
    const { container } = render(<XbarChart chart={{ code: "IR", measure: "", equipmentId: "", subgroupSize: 5, centerX: 0.9, uclX: 0.95, lclX: 0.85,
      centerR: null, uclR: null, points: [{ at: "2026-12-01T00:00:00Z", mean: 0.9, range: 0.1, signals: null }, { at: "2026-12-01T01:00:00Z", mean: 1.0, range: 0.1, signals: "R1" }] }} />);
    expect(container.querySelectorAll("circle.dot.out")).toHaveLength(1);
    expect(container.textContent).toContain("UCL");
    expect(container.textContent).toContain("LCL");
  });
  it("파레토: 누적 80% 밖 항목은 옅게", () => {
    const { container } = render(<ParetoBars rows={[{ key: "a", name: "A", minutes: 90, cumulative: 0.9 }, { key: "b", name: "B", minutes: 10, cumulative: 1 }]} />);
    expect(container.querySelectorAll("path.bar.dim")).toHaveLength(1);
  });
});

describe("API 클라이언트", () => {
  it("ProblemDetails 를 ApiError(status, code, detail)로 바꾼다", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({ title: "업무 규칙 위반", detail: "완료할 수 없음", code: "x_code" }),
      { status: 422, headers: { "content-type": "application/problem+json" } })));
    await expect(api("/x")).rejects.toMatchObject({ status: 422, code: "x_code", message: "완료할 수 없음" });
  });
  it("204 는 undefined", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 204 })));
    expect(await api("/x")).toBeUndefined();
  });
});
