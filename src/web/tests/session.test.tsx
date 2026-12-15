import { act, cleanup, render } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { SessionProvider, useSession } from "@/components/session";
import { api, loadSession, saveSession } from "@/lib/api";

function session(token: string) {
  return { token, userId: "sv.choi", permissions: [], roles: [], expiresAt: new Date(Date.now() + 5000).toISOString() };
}

function Current() {
  return <span>{useSession().session?.token ?? "로그인 필요"}</span>;
}

afterEach(() => {
  cleanup();
  saveSession(null);
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

it("조회하지 않아도 만료 시 화면과 저장소에서 세션을 지운다", () => {
  vi.useFakeTimers();
  saveSession(session("first"));
  const view = render(<SessionProvider><Current /></SessionProvider>);
  expect(view.container.textContent).toBe("first");
  act(() => { vi.advanceTimersByTime(5000); });
  expect(view.container.textContent).toBe("로그인 필요");
  expect(sessionStorage.getItem("mes.session")).toBeNull();
});

it("이전 세션의 401은 새 로그인을 유지하고 현재 세션의 401만 처리한다", async () => {
  vi.stubGlobal("fetch", async () => new Response(null, { status: 401 }));
  saveSession(session("first"));
  const pending = api("/test");
  saveSession(session("second"));
  await expect(pending).rejects.toMatchObject({ status: 401 });
  expect(loadSession()?.token).toBe("second");
  await expect(api("/test")).rejects.toMatchObject({ status: 401 });
  expect(loadSession()).toBeNull();
});
