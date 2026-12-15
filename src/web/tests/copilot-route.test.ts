// @vitest-environment node
import { afterEach, expect, it, vi } from "vitest";
import { POST } from "@/app/api/copilot/chat/route";

afterEach(() => {
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

it("지정한 채팅 서버에만 인증 정보와 질문을 전달한다", async () => {
  vi.stubEnv("COPILOT_API_URL", "https://copilot.example/");
  const upstream = vi.fn().mockResolvedValue(new Response("event: done\n\ndata: {}\n\n", {
    headers: { "Content-Type": "text/event-stream", "Set-Cookie": "private=1" },
  }));
  vi.stubGlobal("fetch", upstream);
  const request = new Request("http://localhost/api/copilot/chat", {
    method: "POST", headers: { Authorization: "Bearer test", Cookie: "session=private" }, body: "{}",
  });
  const response = await POST(request);
  const [url, options] = upstream.mock.calls[0];
  expect(url).toBe("https://copilot.example/v1/chat");
  expect(options.redirect).toBe("error");
  expect(options.body).toBe("{}");
  const headers = new Headers(options.headers);
  expect(headers.get("authorization")).toBe("Bearer test");
  expect(headers.has("cookie")).toBe(false);
  expect(response.headers.has("set-cookie")).toBe(false);
  expect(response.headers.get("cache-control")).toContain("no-store");
  expect(await response.text()).toContain("event: done");
});

it("인증이 없거나 서버 주소가 비어 있으면 요청을 전달하지 않는다", async () => {
  const upstream = vi.fn();
  vi.stubGlobal("fetch", upstream);
  const request = new Request("http://localhost/api/copilot/chat", { method: "POST" });
  vi.stubEnv("COPILOT_API_URL", "");
  expect((await POST(request)).status).toBe(503);
  vi.stubEnv("COPILOT_API_URL", "https://copilot.example");
  expect((await POST(request)).status).toBe(401);
  expect(upstream).not.toHaveBeenCalled();
});
