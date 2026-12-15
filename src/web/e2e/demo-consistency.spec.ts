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

test("조회 장애 후 재전송하고 인증 만료 후 새 세션에서 다시 조회한다", async ({ page }) => {
  await login(page, "sv.choi");
  const launch = page.getByRole("button", { name: "Copilot", exact: true });
  const dialog = page.getByRole("dialog");
  const draft = dialog.getByLabel("Copilot 질문");
  const send = dialog.getByRole("button", { name: "전송" });
  const turns = dialog.getByRole("article");
  const question = "최근 24시간 불량 급증 현황 알려줘";
  await launch.click();
  await page.route("**/api/copilot/chat", route => route.fulfill({
    contentType: "text/event-stream",
    body: 'event: error\ndata: {"error":"mes_unavailable"}\n\n',
  }), { times: 1 });
  await draft.fill(question);
  await send.click();
  await expect(dialog.getByRole("alert")).toContainText("연결 복구 후");
  await expect(draft).toHaveValue(question);
  await expect(turns).toHaveCount(0);
  await send.click();
  await expect(turns).toContainText("근거: mes:defect_spike");

  await page.route("**/api/copilot/chat", route => route.fulfill({ status: 401 }), { times: 1 });
  await draft.fill(question);
  await send.click();
  await expect(page).toHaveURL(/\/login$/);
  expect(await page.evaluate(() => sessionStorage.getItem("mes.session"))).toBeNull();
  await login(page, "sv.choi");
  await launch.click();
  await expect(turns).toHaveCount(0);
  await expect(draft).toHaveValue("");
  await draft.fill(question);
  await send.click();
  await expect(turns).toContainText("근거: mes:defect_spike");
});

test("인수인계 초안은 설비와 전체 라인 품질의 근거를 각각 연다", async ({ page }) => {
  await login(page, "sv.choi");
  await page.getByRole("button", { name: "Copilot", exact: true }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByRole("button", { name: "CHG-03 교대 인수인계 작성해줘" }).click();
  await dialog.getByRole("button", { name: "전송" }).click();
  const turn = dialog.getByRole("article");
  await expect(turn).toContainText("교대 인수인계 초안");
  await expect(turn).toContainText("전체 라인 최근 하루 품질");
  for (const [key, source, value] of [
    ["equipment_status", "GET /api/v1/dashboard", "CHG-03"],
    ["defect_spike", "GET /api/v1/insights/defects", "17/64"],
  ]) {
    await turn.getByRole("button", { name: `[근거: mes:${key}#0]`, exact: true }).click();
    await expect(turn.getByLabel("근거 원문")).toContainText(source);
    const panel = turn.getByLabel("근거 원문");
    await expect(panel).toContainText(value);
    await expect(panel).toContainText(key === "equipment_status" ? "현황판 조회" : "품질 집계 종료");
    await expect(panel.locator("time")).toHaveText(/\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} KST/);
  }
});

test("통신 지연 중에는 가동 기록을 현재 상태로 표시하지 않는다", async ({ page }) => {
  await page.route("**/api/v1/dashboard", async route => {
    if (route.request().method() !== "GET") return route.continue();
    const response = await route.fetch();
    const board = await response.json();
    const row = board.equipment.find((e: { id: string }) => e.id === "CHG-03");
    row.communicationStale = true;
    await route.fulfill({ response, json: board });
  });
  await login(page, "sv.choi");
  const card = page.getByTestId("eq-CHG-03");
  await expect(card).toContainText("마지막 기록 · 가동");
  await expect(card).toContainText("현재 상태 미확인");
  await expect(card).not.toContainText("경과");
  await expect(card).toHaveClass(/tone-warning/);
});
