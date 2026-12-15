export type Evidence = { id: string; source: string; text: string; as_of?: string };
export type Answer = { answer: string; evidence: Evidence[] };
export type Turn = Answer & { question: string };

function validEvidence(e: Evidence) {
  if (!e || ![e.id, e.source, e.text].every(v => typeof v === "string")) return false;
  if (e.as_of === undefined) return true;
  return typeof e.as_of === "string" && /T.*(Z|[+-]\d{2}:\d{2})$/.test(e.as_of) &&
    Number.isFinite(Date.parse(e.as_of));
}

export class MesQueryError extends Error {}

export async function readAnswer(stream: ReadableStream<Uint8Array>, onText: (text: string) => void): Promise<Answer> {
  const reader = stream.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  try {
    while (true) {
      const { value, done } = await reader.read();
      buffer += decoder.decode(value, { stream: !done });
      const events = buffer.split(/\r?\n\r?\n/);
      buffer = events.pop() ?? "";
      for (const event of events) {
        const lines = event.split(/\r?\n/);
        const type = lines.find(line => line.startsWith("event:"))?.slice(6).trim();
        if (type !== "error" && type !== "token" && type !== "done") continue;
        const data = JSON.parse(lines.filter(line => line.startsWith("data:")).map(line => line.slice(5)).join("\n"));
        if (type === "error") {
          if (data?.error === "mes_service_auth") throw new MesQueryError("MES 조회 서비스 인증에 실패했습니다. 관리자에게 문의해 주세요.");
          if (data?.error === "mes_unavailable") throw new MesQueryError("MES 조회에 실패했습니다. 연결 복구 후 다시 전송해 주세요.");
          throw new Error("답변 생성 실패");
        }
        if (type === "token" && typeof data.text === "string") onText(data.text);
        if (type === "done") {
          if (typeof data.answer !== "string" || !Array.isArray(data.evidence) ||
            !data.evidence.every(validEvidence)) {
            throw new Error("잘못된 응답");
          }
          return { answer: data.answer, evidence: data.evidence };
        }
      }
      if (done) throw new Error("응답 중단");
    }
  } finally {
    await reader.cancel();
  }
}

export function historyFor(turns: Turn[]) {
  return turns.slice(-10).flatMap(({ question, answer }) => [
    { role: "user", content: question },
    { role: "assistant", content: answer.slice(0, 4000) },
  ]);
}
