import { expect, test } from "@playwright/test";
import { login } from "./helpers";

test("불량 급증 시 현황판과 채팅 본문 및 근거 원문의 설비별 집계가 일치한다", async ({ page }) => {
  await login(page, "sv.choi");
  const panel = page.getByTestId("demo-quality");
  await expect(panel).toContainText("불량 집중 설비");
  const text = await panel.innerText();
  const total = text.match(/최근 24시간 불량\s*(\d+) \/ (\d+)셀/);
  const candidate = text.match(/불량 집중 설비 (\S+) · (\d+) \/ (\d+)셀/);
  if (!total || !candidate) throw new Error("현황판의 판정 수와 설비별 집계가 필요합니다.");
  await page.getByRole("button", { name: "Copilot", exact: true }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Copilot 질문").fill("최근 24시간 불량 급증 현황 알려줘");
  await dialog.getByRole("button", { name: "전송" }).click();
  const turn = dialog.getByRole("article");
  const citations = turn.getByRole("button", { name: /근거: mes:defect_spike#/ });
  await expect(citations.first()).toBeVisible();
  const answer = await turn.innerText();
  for (const [label, ratio] of [
    ["NG 율", `(${total[1]}/${total[2]})`],
    [`설비 ${candidate[1]}:`, `(${candidate[2]}/${candidate[3]})`],
  ]) {
    const line = answer.split("\n").find(row => row.includes(label) && row.includes(ratio));
    const citation = line?.match(/\[근거: mes:defect_spike#\d+\]/)?.[0];
    if (!citation) throw new Error(`${label} ${ratio} 인용이 없습니다.`);
    await turn.getByRole("button", { name: citation, exact: true }).click();
    const source = turn.getByLabel("근거 원문");
    await expect(source).toContainText("GET /api/v1/insights/defects");
    await expect(source).toContainText(label);
    await expect(source).toContainText(ratio);
    await turn.getByRole("button", { name: citation, exact: true }).click();
  }
});
