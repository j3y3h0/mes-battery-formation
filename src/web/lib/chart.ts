/** 차트 계산(순수). 그리기는 components/charts.tsx. */
export function niceTicks(min: number, max: number, count = 5): number[] {
  if (!(max > min)) return [min];
  const raw = (max - min) / count;
  const mag = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * mag).find((s) => s >= raw) ?? raw;
  const start = Math.ceil(min / step) * step;
  const ticks: number[] = [];
  for (let v = start; v <= max + step * 1e-9; v += step) ticks.push(Number(v.toFixed(10)));
  return ticks;
}

export const scale = (d0: number, d1: number, r0: number, r1: number) => (v: number) =>
  d1 === d0 ? (r0 + r1) / 2 : r0 + ((v - d0) / (d1 - d0)) * (r1 - r0);

/** SPC 축 범위: 점과 관리한계를 모두 담고 여백 10%. */
export function spcDomain(values: number[], limits: (number | null)[]): [number, number] {
  const all = [...values, ...limits.filter((x): x is number => x !== null)];
  if (all.length === 0) return [0, 1];
  const lo = Math.min(...all), hi = Math.max(...all);
  const pad = (hi - lo || Math.abs(hi) || 1) * 0.1;
  return [lo - pad, hi + pad];
}

/** 파레토: 큰 순 정렬 + 누적 비율(누적은 표로 보여 준다 — 이중축 금지). 계획 정지는 제외된 상태로 온다. */
export function paretoRows<T extends { minutes: number }>(items: T[]): (T & { share: number; cumulative: number })[] {
  const sorted = [...items].sort((a, b) => b.minutes - a.minutes);
  const total = sorted.reduce((s, x) => s + x.minutes, 0);
  let acc = 0;
  return sorted.map((x) => {
    acc += x.minutes;
    return { ...x, share: total ? x.minutes / total : 0, cumulative: total ? acc / total : 0 };
  });
}
