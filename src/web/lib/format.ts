/** 공장 현지 시각(KST) 표시. 서버는 UTC/오프셋 포함 ISO 를 준다. */
export function kst(iso: string | null | undefined, withDate = true): string {
  if (!iso) return "-";
  const d = new Date(iso);
  const k = new Date(d.getTime() + 9 * 3600_000);
  const p = (n: number) => String(n).padStart(2, "0");
  const hm = `${p(k.getUTCHours())}:${p(k.getUTCMinutes())}`;
  return withDate ? `${p(k.getUTCMonth() + 1)}-${p(k.getUTCDate())} ${hm}` : hm;
}

/** 분 → "2시간 15분" / "45분" / "1일 3시간". */
export function minutesLabel(min: number): string {
  if (!Number.isFinite(min) || min < 0) return "-";
  const m = Math.round(min);
  if (m < 60) return `${m}분`;
  const h = Math.floor(m / 60);
  if (h < 24) return m % 60 ? `${h}시간 ${m % 60}분` : `${h}시간`;
  const d = Math.floor(h / 24);
  return h % 24 ? `${d}일 ${h % 24}시간` : `${d}일`;
}

/** .NET TimeSpan 문자열("1.02:03:04.5", "00:12:00") → 분. */
export function timeSpanMinutes(ts: string): number {
  const m = /^(?:(\d+)\.)?(\d+):(\d+):(\d+)(?:\.\d+)?$/.exec(ts);
  if (!m) return NaN;
  const [, d, h, mi, s] = m;
  return (Number(d ?? 0) * 24 + Number(h)) * 60 + Number(mi) + Number(s) / 60;
}

export const pct = (r: number, digits = 1) => (Number.isFinite(r) ? `${(r * 100).toFixed(digits)}%` : "-");
export const num = (n: number, digits = 0) => n.toLocaleString("ko-KR", { minimumFractionDigits: digits, maximumFractionDigits: digits });

/** 측정값 표시: 자릿수 고정, 값 없음은 "-". (서버는 double 그대로 준다 — 표시 자릿수는 화면 책임) */
export const measure = (v: number | null | undefined, digits: number) =>
  v == null || !Number.isFinite(v) ? "-" : v.toFixed(digits);
