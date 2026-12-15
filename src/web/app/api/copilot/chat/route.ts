// 브라우저 쿠키와 기타 헤더는 전달하지 않는다. 서버에서 지정한 채팅 경로만 허용한다.
export async function POST(request: Request) {
  const base = process.env.COPILOT_API_URL;
  if (!base) return new Response(null, { status: 503 });
  const authorization = request.headers.get("authorization");
  if (!authorization?.startsWith("Bearer ")) return new Response(null, { status: 401 });
  try {
    const upstream = await fetch(base.replace(/\/$/, "") + "/v1/chat", {
      method: "POST",
      headers: { authorization, "Content-Type": "application/json", Accept: "text/event-stream" },
      body: await request.text(),
      redirect: "error",
      cache: "no-store",
      signal: request.signal,
    });
    if (!upstream.ok) return new Response(null, { status: upstream.status });
    if (!upstream.headers.get("content-type")?.startsWith("text/event-stream")) {
      await upstream.body?.cancel();
      return new Response(null, { status: 502 });
    }
    return new Response(upstream.body, {
      headers: { "Content-Type": "text/event-stream", "Cache-Control": "no-store, no-transform", "X-Accel-Buffering": "no" },
    });
  } catch {
    return new Response(null, { status: 502 });
  }
}
