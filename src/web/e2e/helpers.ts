import { expect, type Page, type TestInfo } from "@playwright/test";
import path from "path";

export const API = "http://localhost:5000";

export async function login(page: Page, userId: string) {
  await page.goto("/login");
  await page.getByTestId(`login-${userId}`).click();
  await expect(page.getByTestId("current-user")).toHaveText(userId);
}

/** CAPTURE=1 일 때만 docs/screenshots/{프로젝트}/{이름}.png 로 저장(문서용). */
export async function capture(page: Page, info: TestInfo, name: string) {
  if (process.env.CAPTURE !== "1") return;
  await page.waitForLoadState("networkidle");
  await page.screenshot({ path: path.resolve(__dirname, "../../../docs/screenshots", info.project.name, `${name}.png`), fullPage: true });
}

export async function tokenFor(userId: string): Promise<string> {
  const r = await fetch(`${API}/api/v1/auth/token`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ userId }) });
  return (await r.json()).accessToken;
}
