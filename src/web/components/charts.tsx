"use client";
import { useState, type ReactNode } from "react";
import { niceTicks, scale, spcDomain } from "@/lib/chart";
import { kst, minutesLabel, pct } from "@/lib/format";
import type { Oee, SpcChart } from "@/lib/types";

type Tip = { x: number; y: number; content: ReactNode } | null;

function Tooltip({ tip }: { tip: Tip }) {
  if (!tip) return null;
  return <div className="tooltip" role="status" style={{ left: tip.x, top: tip.y }}>{tip.content}</div>;
}

/** 충방전기별 OEE(단일 계열 가로 막대, 목표 85% 기준선). 막대 4~8개라 값 직접 표기. 호버 = A·P·Q 분해. */
export function OeeBars({ rows, target = 0.85 }: { rows: Oee[]; target?: number }) {
  const [tip, setTip] = useState<Tip>(null);
  const W = 560, rowH = 34, left = 64, right = 56, top = 8;
  const H = top + rows.length * rowH + 24;
  const x = scale(0, 1, left, W - right);
  return (
    <div className="chart-wrap" onMouseLeave={() => setTip(null)}>
      <svg className="chart" viewBox={`0 0 ${W} ${H}`} role="img" aria-label="설비별 OEE 막대 차트">
        <g className="grid">{[0, 0.25, 0.5, 0.75, 1].map((t) => <line key={t} x1={x(t)} x2={x(t)} y1={top} y2={H - 20} />)}</g>
        {[0, 0.5, 1].map((t) => <text key={t} x={x(t)} y={H - 6} textAnchor="middle">{pct(t, 0)}</text>)}
        {rows.map((r, i) => {
          const y = top + i * rowH + 6, h = rowH - 14, w = Math.max(0, x(Math.min(r.oee, 1)) - left);
          return (
            <g key={r.equipmentId}>
              <text x={left - 8} y={y + h / 2 + 4} textAnchor="end">{r.equipmentId}</text>
              <path className="bar" d={`M${left},${y} h${Math.max(w - 4, 0)} a4,4 0 0 1 4,4 v${h - 8} a4,4 0 0 1 -4,4 h${-Math.max(w - 4, 0)} z`} />
              <text x={left + w + 6} y={y + h / 2 + 4} className="label-strong">{pct(r.oee)}</text>
              <rect className="hit" x={left} y={y - 4} width={W - left - right} height={h + 8}
                onMouseMove={(e) => {
                  const b = (e.currentTarget.ownerSVGElement as SVGSVGElement).getBoundingClientRect();
                  setTip({ x: ((left + w) / W) * b.width, y: (y / H) * b.height, content: (
                    <span><strong>{r.equipmentId}</strong> OEE {pct(r.oee)}<br />가동률 {pct(r.availability)} · 성능 {pct(r.performance)} · 품질 {pct(r.quality)}<br />
                      양품 {r.good}/{r.total} · 비가동 {minutesLabel(r.downtimeMinutes)}</span>) });
                }} />
            </g>
          );
        })}
        <line className="target" x1={x(target)} x2={x(target)} y1={top - 4} y2={H - 20} />
        <text x={x(target)} y={top - 6 + 2} textAnchor="middle" className="label-strong" dy={-2}>목표 {pct(target, 0)}</text>
      </svg>
      <Tooltip tip={tip} />
    </div>
  );
}

/** X̄ 관리도: 단일 선 + 점, 관리한계(UCL/CL/LCL)는 실선(점선 금지) + 오른쪽 이름표. 이탈 점은 위험색 + 표에서 규칙명. */
export function XbarChart({ chart }: { chart: SpcChart }) {
  const [tip, setTip] = useState<Tip>(null);
  const pts = chart.points;
  const W = 1100, H = 300, left = 52, right = 84, top = 12, bottom = 28; // 전체 폭 패널용(글자 크기가 화면 폭에 맞게)
  const [d0, d1] = spcDomain(pts.map((p) => p.mean), [chart.uclX, chart.lclX, chart.centerX]);
  const x = scale(0, Math.max(pts.length - 1, 1), left, W - right);
  const y = scale(d0, d1, H - bottom, top);
  const ticks = niceTicks(d0, d1, 4);
  const path = pts.map((p, i) => `${i ? "L" : "M"}${x(i).toFixed(1)},${y(p.mean).toFixed(1)}`).join(" ");
  const limit = (v: number | null, name: string, cls: string) => v === null ? null : (
    <g>
      <line className={cls} x1={left} x2={W - right} y1={y(v)} y2={y(v)} />
      <text x={W - right + 6} y={y(v) + 4}>{name} {v.toFixed(3)}</text>
    </g>
  );
  return (
    <div className="chart-wrap" onMouseLeave={() => setTip(null)}>
      <svg className="chart" viewBox={`0 0 ${W} ${H}`} role="img" aria-label={`${chart.code} X바 관리도`}>
        <g className="grid">{ticks.map((t) => <line key={t} x1={left} x2={W - right} y1={y(t)} y2={y(t)} />)}</g>
        {ticks.map((t) => <text key={t} x={left - 6} y={y(t) + 4} textAnchor="end">{t}</text>)}
        <line className="baseline" x1={left} x2={W - right} y1={H - bottom} y2={H - bottom} />
        {limit(chart.uclX, "UCL", "limit")}
        {limit(chart.centerX, "CL", "center")}
        {limit(chart.lclX, "LCL", "limit")}
        <path className="line" d={path} />
        {pts.map((p, i) => (
          <circle key={i} className={`dot ${p.signals ? "out" : ""}`} cx={x(i)} cy={y(p.mean)} r={p.signals ? 5 : 3.5} />
        ))}
        {pts.length > 0 && <text x={left} y={H - 8}>{kst(pts[0].at)}</text>}
        {pts.length > 1 && <text x={W - right} y={H - 8} textAnchor="end">{kst(pts[pts.length - 1].at)}</text>}
        {pts.map((p, i) => (
          <rect key={`h${i}`} className="hit" x={x(i) - (W - left - right) / Math.max(pts.length, 1) / 2} y={top}
            width={(W - left - right) / Math.max(pts.length, 1)} height={H - top - bottom}
            onMouseMove={(e) => {
              const b = (e.currentTarget.ownerSVGElement as SVGSVGElement).getBoundingClientRect();
              setTip({ x: (x(i) / W) * b.width, y: (y(p.mean) / H) * b.height, content: (
                <span><strong>{kst(p.at)}</strong> X̄ {p.mean.toFixed(4)} · R {p.range.toFixed(4)}{p.signals && <><br />⚠ {p.signals}</>}</span>) });
            }} />
        ))}
      </svg>
      <Tooltip tip={tip} />
    </div>
  );
}

/** 비가동 파레토: 큰 순 가로 막대(단일 계열). 누적 비율은 옆 표(이중축 대신). 상위 80% 안은 진하게, 나머지는 옅게. */
export function ParetoBars({ rows }: { rows: { key: string; name: string; minutes: number; cumulative: number }[] }) {
  const [tip, setTip] = useState<Tip>(null);
  const W = 560, rowH = 30, left = 170, right = 70, top = 4;
  const H = top + rows.length * rowH + 4;
  const max = Math.max(...rows.map((r) => r.minutes), 1);
  const x = scale(0, max, left, W - right);
  let prev = 0;
  return (
    <div className="chart-wrap" onMouseLeave={() => setTip(null)}>
      <svg className="chart" viewBox={`0 0 ${W} ${H}`} role="img" aria-label="비가동 사유 파레토">
        <line className="baseline" x1={left} x2={left} y1={top} y2={H} />
        {rows.map((r, i) => {
          const y = top + i * rowH + 5, h = rowH - 12, w = Math.max(x(r.minutes) - left, 1);
          const vital = prev < 0.8;
          prev = r.cumulative;
          return (
            <g key={r.key}>
              <text x={left - 8} y={y + h / 2 + 4} textAnchor="end">{r.name.length > 14 ? r.name.slice(0, 13) + "…" : r.name}</text>
              <path className={`bar ${vital ? "" : "dim"}`} d={`M${left},${y} h${Math.max(w - 4, 0)} a4,4 0 0 1 4,4 v${h - 8} a4,4 0 0 1 -4,4 h${-Math.max(w - 4, 0)} z`} />
              <text x={left + w + 6} y={y + h / 2 + 4}>{minutesLabel(r.minutes)}</text>
              <rect className="hit" x={0} y={y - 4} width={W} height={h + 8} onMouseMove={(e) => {
                const b = (e.currentTarget.ownerSVGElement as SVGSVGElement).getBoundingClientRect();
                setTip({ x: ((left + w) / W) * b.width, y: (y / H) * b.height, content: <span><strong>{r.name}</strong> {minutesLabel(r.minutes)} · 누적 {pct(r.cumulative, 0)}</span> });
              }} />
            </g>
          );
        })}
      </svg>
      <Tooltip tip={tip} />
    </div>
  );
}
