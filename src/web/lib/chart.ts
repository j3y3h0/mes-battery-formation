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

/** Cpk 판정 색: 1.33 이상 양호, 1.00 이상 주의, 미만 위험(AIAG 관행). 값이 없으면 색 없음. */
export function capabilityTone(cpk: number | null): "good" | "warning" | "critical" | undefined {
  if (cpk === null) return undefined;
  return cpk >= 1.33 ? "good" : cpk >= 1.0 ? "warning" : "critical";
}

/** 히스토그램 가로축: 구간과 규격선을 모두 담는다(규격이 멀면 막대가 좁아지지만, 규격과의 거리가 곧 정보). */
export function histDomain(bins: { lower: number; upper: number }[], specs: (number | null)[]): [number, number] {
  const xs = [...bins.flatMap((b) => [b.lower, b.upper]), ...specs.filter((x): x is number => x !== null)];
  if (xs.length === 0) return [0, 1];
  const lo = Math.min(...xs), hi = Math.max(...xs);
  const pad = (hi - lo || Math.abs(hi) || 1) * 0.05;
  return [lo - pad, hi + pad];
}
