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
