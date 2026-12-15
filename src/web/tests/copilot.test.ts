// @vitest-environment node
import { describe, expect, it, vi } from "vitest";
import { historyFor, readAnswer } from "@/lib/copilot";

function stream(text: string) {
  return new ReadableStream<Uint8Array>({
    start(controller) {
      for (const byte of new TextEncoder().encode(text)) controller.enqueue(Uint8Array.of(byte));
      controller.close();
    },
  });
}

describe("Copilot 채팅", () => {
  it("한글과 이벤트가 여러 조각으로 갈라져도 근거와 최종 답변을 복원한다", async () => {
    const onText = vi.fn();
    const result = { answer: "가동 [근거: mes:oee#0]", evidence: [{ id: "mes:oee#0", source: "MES", text: "원문" }] };
    const events = 'event: tool_start\ndata: {}\n\nevent: token\r\ndata: {"text":"가동"}\r\n\r\n' +
      "event: done\ndata: " + JSON.stringify(result) + "\n\n";
    expect(await readAnswer(stream(events), onText)).toEqual(result);
    expect(onText).toHaveBeenCalledWith("가동");
  });

  it.each(["event: error\ndata: {}\n\n", 'event: token\ndata: {"text":"미완성"}\n\n', "event: done\ndata: {}\n\n"])(
    "오류와 중단된 응답을 완료로 처리하지 않는다 (%s)", async raw => {
      await expect(readAnswer(stream(raw), vi.fn())).rejects.toThrow();
    },
  );

  it("최신 열 쌍의 대화만 보내고 근거 원문은 제외한다", () => {
    const history = historyFor(Array.from({ length: 11 }, (_, i) => ({
      question: String(i), answer: "가".repeat(4010), evidence: [{ id: "id", source: "문서", text: "원문" }],
    })));
    expect(history).toHaveLength(20);
    expect(history[0]).toEqual({ role: "user", content: "1" });
    expect(history[19]).toEqual({ role: "assistant", content: "가".repeat(4000) });
  });
});

it.each([
  ["mes_unavailable", "연결 복구 후"],
  ["mes_service_auth", "관리자에게 문의"],
  ["unknown", "답변 생성 실패"],
])("서비스 오류 %s에 정해진 문구만 표시한다", async (error, message) => {
  const body = stream(`event: error\ndata: ${JSON.stringify({ error, detail: "internal" })}\n\n`);
  await expect(readAnswer(body, vi.fn())).rejects.toThrow(message);
});

it.each(["2026-12-01T03:00:00", "broken", 10])("잘못된 근거 시각 %s은 거부한다", async as_of => {
  const result = { answer: "조회", evidence: [{ id: "mes:equipment_status#0", source: "MES", text: "상태", as_of }] };
  await expect(readAnswer(stream("event: done\ndata: " + JSON.stringify(result) + "\n\n"), vi.fn())).rejects.toThrow("잘못된 응답");
});
