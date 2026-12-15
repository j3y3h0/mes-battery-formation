import { readFile } from "node:fs/promises";
import { expect, test } from "@playwright/test";
import { login } from "./helpers";

test("통신 지연 시드의 마지막 가동 기록을 현황판과 인수인계에 일관되게 표시한다", async ({ page }) => {
  await login(page, "sv.choi");
  await expect(page.getByTestId("demo-quality")).toContainText("설비 통신 지연");
  const card = page.getByTestId("eq-CHG-03");
  await expect(card).toContainText("마지막 기록 · 가동");
  await expect(card).toContainText("현재 상태 미확인");
  await expect(card).not.toContainText("경과");
  await expect(card).toHaveClass(/tone-warning/);
  await expect(page.getByTestId("eq-CHG-04")).not.toContainText("통신 지연");
  await expect(page.getByTestId("kpi-alarms")).toContainText("0");

  await page.getByRole("button", { name: "Copilot", exact: true }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByRole("button", { name: "CHG-03 교대 인수인계 작성해줘" }).click();
  await dialog.getByRole("button", { name: "전송" }).click();
  const turn = dialog.getByRole("article");
  await expect(turn).toContainText("지정 설비 마지막 기록");
  await expect(turn).not.toContainText("지정 설비 현재 상태");
  await expect(turn).toContainText("현재 상태 미확인, 마지막 기록 Running");
  await turn.getByRole("button", { name: "[근거: mes:equipment_status#0]", exact: true }).click();
  const source = turn.getByLabel("근거 원문");
  await expect(source).toContainText("GET /api/v1/dashboard");
  await expect(source).toContainText("활성 알람 0건, 통신 지연 있음");
  await expect(source.locator("time")).toContainText("KST");

  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await turn.getByRole("button", { name: "초안 복사" }).click();
  await expect(turn.getByRole("status")).toContainText("복사했습니다");
  const copied = await page.evaluate(() => navigator.clipboard.readText());
  const downloading = page.waitForEvent("download");
  await turn.getByRole("button", { name: "TXT 저장" }).click();
  const file = await downloading;
  expect(file.suggestedFilename()).toMatch(/^MES-교대-인수인계-.*\.txt$/);
  const saved = await readFile(await file.path(), "utf8");
  expect(saved).toBe(copied.replaceAll("\r\n", "\n"));
  expect(saved).toContain("현재 상태 미확인, 마지막 기록 Running");
  expect(saved).toContain("현황판 조회");
  expect(saved).toContain("품질 집계 종료");
  expect(saved).toContain("GET /api/v1/insights/defects");
  expect(saved).not.toContain("작성해줘");
});
