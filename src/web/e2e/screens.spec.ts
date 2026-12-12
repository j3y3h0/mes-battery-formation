import { expect, test } from "@playwright/test";
import { capture, login } from "./helpers";

// 화면별 렌더링 확인 + 캡처(데스크톱·태블릿). 데이터는 API 의 데모 이력(DemoScenario, 시뮬레이션).
test.describe("화면", () => {
  test("로그인 화면은 역할별 개인 계정을 보여 준다", async ({ page }, info) => {
    await page.goto("/login");
    await expect(page.getByTestId("login-op.park")).toBeVisible();
    await expect(page.getByTestId("login-svc.collector")).toHaveCount(0); // 서비스 계정은 화면 로그인 대상 아님
    await capture(page, info, "01-login");
  });

  test("현황판: 설비 상태·KPI·실시간 연결", async ({ page }, info) => {
    await login(page, "sv.choi");
    await expect(page.getByTestId("eq-CHG-03")).toContainText("알람 정지");
    await expect(page.getByTestId("eq-CHG-04")).toContainText("가동");
    await expect(page.getByTestId("kpi-alarms")).toContainText("1");
    await expect(page.getByTestId("live")).toContainText("실시간 연결");
    await capture(page, info, "02-dashboard");
  });

  test("OEE·SPC·파레토", async ({ page }, info) => {
    await login(page, "qa.lee");
    await page.goto("/performance");
    await expect(page.getByTestId("oee-panel").locator("path.bar").first()).toBeVisible();
    await expect(page.getByTestId("spc-panel").locator("circle.dot").first()).toBeVisible();
    await expect(page.getByTestId("hold-recs")).toBeVisible();
    await expect(page.getByTestId("cpk")).toContainText(/\d\.\d\d/);
    await expect(page.getByTestId("capability").locator("path.bar").first()).toBeVisible();
    await expect(page.getByTestId("capability")).toContainText("GC-P55-v1");
    await expect(page.getByTestId("pareto-panel")).toContainText("프로브");
    await capture(page, info, "03-performance");
  });

  test("디지털 트윈: 3D 라인 배치·2D 평면도·표 보기", async ({ page }, info) => {
    await login(page, "sv.choi");
    await page.goto("/twin");
    await expect(page.getByTestId("twin-canvas")).toBeVisible(); // 헤드리스 크로미움도 WebGL(소프트웨어)로 그린다
    await expect(page.getByTestId("twin-fps")).toBeVisible({ timeout: 30_000 }); // 소프트웨어 WebGL 러너는 첫 측정 창까지 수 초
    await expect(page.getByTestId("live")).toContainText("실시간 연결");
    await capture(page, info, "12-twin-3d");
    await page.getByTestId("view-2d").click();
    await expect(page.getByTestId("twin2d-CHG-03")).toContainText("알람 정지"); // 색만이 아니라 글자로
    await expect(page.getByTestId("twin2d-GRD-01")).toBeVisible();
    await capture(page, info, "13-twin-2d");
    await page.getByTestId("view-table").click();
    await expect(page.getByTestId("twin-row-CHG-04")).toContainText("가동");
    await expect(page.getByTestId("twin-table").locator("tbody tr")).toHaveCount(10); // 입고 + 설비 8 + 버퍼
  });

  test("디지털 트윈 렌더 성능: 설비 8대 + 트레이 48개(가상) 이동 중 프레임", async ({ page }, info) => {
    await login(page, "sv.choi");
    await page.goto("/twin?trays=48");
    await expect(page.getByTestId("twin-stress")).toContainText("48");
    const fps = page.getByTestId("twin-fps");
    await expect(fps).toBeVisible({ timeout: 30_000 });
    const samples: { fps: number; p95Ms: number }[] = [];
    for (let i = 0; i < 8; i++) { // 1초 창 8개(2초마다 트레이 일부 이동 → 애니메이션 포함)
      await page.waitForTimeout(1000);
      samples.push({ fps: Number(await fps.getAttribute("data-fps")), p95Ms: Number(await fps.getAttribute("data-p95")) });
    }
    const out = { project: info.project.name, viewport: page.viewportSize(), samples };
    console.log(`twin-fps ${JSON.stringify(out)}`);
    await info.attach("twin-fps.json", { body: JSON.stringify(out, null, 2), contentType: "application/json" });
    expect(samples.every((s) => s.fps > 0)).toBe(true); // 측정이 돈다는 것만 확인 — 60fps 판단은 문서(실행 환경마다 다름)
  });

  test("작업지시·역추적·알람·비가동·레시피·감사·ERP", async ({ page }, info) => {
    await login(page, "sv.choi");
    await page.goto("/work-orders");
    await expect(page.getByTestId("wo-table")).toContainText("WO-PO-DEMO-0001");
    await capture(page, info, "04-work-orders");

    await page.goto("/trace");
    await page.getByTestId("cell-input").fill("CD01000001");
    await page.getByRole("button", { name: "조회" }).click();
    await expect(page.getByTestId("trace-result")).toContainText("CHG-01");
    await expect(page.getByTestId("trace-result")).toContainText("그레이딩");
    await capture(page, info, "05-trace");

    await page.goto("/alarms");
    await expect(page.getByTestId("alarm-list")).toContainText("챔버 과온");
    await capture(page, info, "06-alarms");

    await page.goto("/downtime");
    await expect(page.getByTestId("downtime-pending")).toContainText("CHG-03");
    await capture(page, info, "07-downtime");

    await page.goto("/recipes");
    await expect(page.getByTestId("param-diff")).toBeVisible();
    await capture(page, info, "08-recipes");

    await login(page, "admin.it");
    await page.goto("/audit");
    await expect(page.getByTestId("audit-table")).toContainText("sv.choi");
    await capture(page, info, "09-audit");
    await page.goto("/erp");
    await expect(page.getByTestId("outbox")).toContainText("재고 이동");
    await capture(page, info, "10-erp");
    await page.goto("/terminals");
    await expect(page.getByTestId("kpi-outdated")).toContainText("28.6%"); // 데모: 7대 중 2대 구버전
    await expect(page.getByTestId("terminals")).toContainText("TERM-F1-GRD01");
    await capture(page, info, "11-terminals");
  });
});
