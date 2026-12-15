import type { Answer, Evidence } from "./copilot";

export function evidenceTime(item: Evidence) {
  if (!item.as_of) return null;
  const label = item.id.startsWith("mes:equipment_status#") ? "현황판 조회" :
    item.id.startsWith("mes:defect_spike#") ? "품질 집계 종료" : null;
  if (!label) return null;
  const local = new Date(Date.parse(item.as_of) + 9 * 3600_000).toISOString().slice(0, 19).replace("T", " ");
  return { label, value: local + " KST" };
}

/** 완료된 초안 한 건에서 본문에 인용된 근거만 인용 순서대로 내보낸다. */
export function handoverReport({ answer, evidence }: Answer): string | null {
  if (!answer.startsWith("교대 인수인계 초안\n")) return null;
  const ids = new Set<string>();
  for (const match of answer.matchAll(/\[근거:\s*([^\]]+)\]/g)) {
    for (const id of match[1].split(",")) ids.add(id.trim());
  }
  if (!ids.size) return null;
  const sections = [answer, "인용 근거"];
  for (const id of ids) {
    const matches = evidence.filter(item => item.id === id);
    if (matches.length !== 1) return null;
    const item = matches[0];
    const time = evidenceTime(item);
    sections.push([
      `[${id}] ${item.source}`,
      time ? `${time.label} ${time.value}` : "기준 시각 미제공",
      item.text,
    ].join("\n"));
  }
  return sections.join("\n\n") + "\n";
}
