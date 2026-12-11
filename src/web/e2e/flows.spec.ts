import { expect, test } from "@playwright/test";
import { API, login, tokenFor } from "./helpers";

// 업무 흐름(데스크톱만). screens.spec 뒤에 실행되어도 되도록 서로 다른 대상을 쓴다.
test.describe("업무 흐름", () => {
  test("작업자는 감사·ERP 메뉴가 없고 비가동 사유를 입력하면 대기 목록에서 빠진다", async ({ page }) => {
    await login(page, "op.park");
    await expect(page.getByRole("link", { name: "감사" })).toHaveCount(0);
    await expect(page.getByRole("link", { name: "ERP 모니터" })).toHaveCount(0);
    await page.goto("/downtime");
    const row = page.getByTestId("downtime-pending").locator("tr", { hasText: "CHG-03" });
    await row.getByRole("combobox").selectOption("DT-EQ-02");
    await row.getByRole("button", { name: "저장" }).click();
    await expect(page.getByTestId("downtime-pending").locator("tr", { hasText: "CHG-03" })).toHaveCount(0);
  });

  test("품질은 승인 대기 레시피를 승인하고, 작성자 분리가 지켜진다", async ({ page }) => {
    await login(page, "qa.lee");
    await page.goto("/recipes");
    await page.getByRole("button", { name: "승인", exact: true }).click();
    await expect(page.getByText("승인(활성)").first()).toBeVisible();
    await expect(page.getByTestId("param-diff")).toHaveCount(0);
  });

  test("설비 이벤트가 새로 고침 없이 현황판에 반영된다(SignalR)", async ({ page }) => {
    await login(page, "sv.choi");
    await expect(page.getByTestId("live")).toContainText("실시간 연결");
    await expect(page.getByTestId("eq-OCV-01")).toContainText("대기");
    const token = await tokenFor("svc.collector");
    const r = await fetch(`${API}/api/v1/equipment/events`, {
      method: "POST",
      headers: { "content-type": "application/json", authorization: `Bearer ${token}` },
      body: JSON.stringify({ idempotencyKey: `e2e:OCV-01:${Date.now()}`, equipmentId: "OCV-01", type: 1, occurredAt: new Date().toISOString(), state: 4 }),
    });
    expect(r.ok).toBeTruthy();
    await expect(page.getByTestId("eq-OCV-01")).toContainText("정비");
  });

  test("역추적 → 같은 트레이 정방향 추적", async ({ page }) => {
    await login(page, "qa.lee");
    await page.goto("/trace");
    await page.getByTestId("cell-input").fill("CD02000005");
    await page.getByRole("button", { name: "조회" }).click();
    await page.getByRole("button", { name: "정방향 추적 조건에 트레이 넣기" }).click();
    await page.getByRole("button", { name: "추적", exact: true }).click();
    await expect(page.getByTestId("forward-result")).toContainText("32개");
  });

  test("반장이 작업지시를 완료하면 상태가 바뀌고 ERP 실적은 아웃박스에 쌓인다", async ({ page }) => {
    await login(page, "sv.choi");
    await page.goto("/work-orders");
    const row = page.locator("tr", { hasText: "WO-PO-DEMO-0001" });
    await row.getByRole("button", { name: "완료" }).click();
    // 행 전체에 "완료"를 찾으면 버튼 글자에 먼저 걸려 요청이 끝나기 전에 통과한다(간헐 실패) → 상태 칸과 버튼 사라짐을 본다
    await expect(row.getByRole("button", { name: "완료" })).toHaveCount(0);
    await expect(row.locator("td").nth(3)).toHaveText("완료");
    await login(page, "admin.it");
    await page.goto("/erp");
    await expect(page.getByTestId("outbox")).toContainText("생산 실적");
  });
});
