import { expect, test, type Page } from "@playwright/test";
import { API, login, tokenFor } from "../e2e/helpers";

// A-2 데모 영상 대본(장면 순서 = docs/DEMO.md '데모 영상'). 화면 위 자막으로 장면을 설명한다.
// 시드 고정(Mes:Demo:Seed, 기본 시드) + 설비 이벤트는 스크립트가 직접 넣음 → 재현 가능.
const PAUSE = 1800;

async function caption(page: Page, step: string, text: string) {
  await page.evaluate(
    ([s, t]) => {
      document.getElementById("demo-caption")?.remove();
      const d = document.createElement("div");
      d.id = "demo-caption";
      d.style.cssText =
        "position:fixed;left:50%;bottom:24px;transform:translateX(-50%);z-index:99999;background:rgba(17,24,39,.92);color:#fff;" +
        "padding:10px 18px;border-radius:8px;font:600 18px/1.4 sans-serif;box-shadow:0 4px 16px rgba(0,0,0,.3);max-width:1100px;text-align:center";
      d.innerHTML = `<span style="opacity:.7">${s}</span>&nbsp;&nbsp;${t}<div style="font:400 12px sans-serif;opacity:.7;margin-top:2px">개인 프로젝트 / 가상 공장 · 시뮬레이션 데이터</div>`;
      document.body.appendChild(d);
    },
    [step, text],
  );
  await page.waitForTimeout(PAUSE);
}

async function equipmentEvent(equipmentId: string, state: number, n: number) {
  const token = await tokenFor("svc.collector");
  const r = await fetch(`${API}/api/v1/equipment/events`, {
    method: "POST",
    headers: { "content-type": "application/json", authorization: `Bearer ${token}` },
    body: JSON.stringify({ idempotencyKey: `demo-video:${equipmentId}:${n}`, equipmentId, type: 1, occurredAt: new Date().toISOString(), state }),
  });
  expect(r.ok).toBeTruthy();
}

test("데모 영상: 로그인 → 현황판 실시간 → 역추적 → 레시피 승인 → OEE·SPC → 디지털 트윈", async ({ page }) => {
  // 1. 로그인
  await page.goto("/login");
  await caption(page, "1/6", "역할별 로그인 — 반장·작업자·품질·관리자 메뉴가 다르다");
  await login(page, "sv.choi");

  // 2. 현황판 실시간 갱신(SignalR)
  await expect(page.getByTestId("live")).toContainText("실시간 연결");
  await caption(page, "2/6", "현황판 — 설비 이벤트가 새로 고침 없이 반영된다(SignalR)");
  const card = page.getByTestId("eq-OCV-01");
  await card.scrollIntoViewIfNeeded();
  await equipmentEvent("OCV-01", 4, 1);
  await expect(card).toContainText("정비");
  await caption(page, "2/6", "OCV-01 정비 이벤트 수신 → 카드가 바로 바뀜");

  // 3. 역추적
  await page.goto("/trace");
  await caption(page, "3/6", "셀 역추적 — 셀 한 개의 전체 이력과 같은 트레이 동료(실측 0.8 ms, 인덱스)");
  await page.getByTestId("cell-input").pressSequentially("CD02000005", { delay: 60 });
  await page.getByRole("button", { name: "조회" }).click();
  await page.waitForLoadState("networkidle");
  await caption(page, "3/6", "공정 이력·측정값·등급이 append-only 이력에서 나온다");
  await page.getByRole("button", { name: "정방향 추적 조건에 트레이 넣기" }).click();
  await page.getByRole("button", { name: "추적", exact: true }).click();
  await expect(page.getByTestId("forward-result")).toContainText("32개");
  await caption(page, "3/6", "정방향 추적 — 같은 트레이 32셀을 한 번에");

  // 4. 레시피 승인(4-eyes): 작성(설비)과 승인(품질) 분리
  await login(page, "qa.lee");
  await page.goto("/recipes");
  await page.waitForLoadState("networkidle");
  await caption(page, "4/6", "레시피 승인 — 작성자와 승인자 분리(4-eyes), 이전 승인본과 파라미터 차이 확인");
  await page.getByRole("button", { name: "승인", exact: true }).click();
  await expect(page.getByText("승인(활성)").first()).toBeVisible();
  await caption(page, "4/6", "품질 담당 승인 → 활성. 승인되지 않은 레시피는 설비 시작 허가가 나지 않는다");

  // 5. OEE · SPC
  await page.goto("/performance");
  await page.waitForLoadState("networkidle");
  await caption(page, "5/6", "OEE(가동률·성능·품질) — 현재 교대");
  await page.getByTestId("spc-panel").evaluate((el) => el.scrollIntoView({ block: "start" })); // 자막이 홀드 권고 표를 가리지 않게
  await caption(page, "5/6", "SPC X̄ 관리도 + 규칙 위반 시 홀드 권고");

  // 6. 디지털 트윈(B-5): 같은 SignalR 이벤트로 3D 라인의 설비 색·글자가 바뀐다
  await page.goto("/twin");
  await expect(page.getByTestId("twin-fps")).toBeVisible();
  await caption(page, "6/6", "디지털 트윈 — 충방전기 → 에이징 → OCV/IR → 그레이딩 라인을 3D 로(three.js)");
  await equipmentEvent("CHG-02", 1, 2);
  await caption(page, "6/6", "CHG-02 가동 이벤트 수신 → 3D 설비 색과 글자가 바로 바뀜(현황판과 같은 이벤트)");
  await page.getByTestId("view-2d").click();
  await caption(page, "6/6", "WebGL 이 없는 PC 는 2D 평면도, 화면 낭독기·키보드 사용자는 표 보기");
  await page.waitForTimeout(PAUSE);
});
