"use client";
import type { Twin } from "@/lib/types";
import { stateMeta } from "@/lib/equipment";
import { TONE_HEX, equipmentTone, layoutLine, placeTrays } from "@/lib/twin";

const PX = 46; // 1 단위 = 46px
const TRAY = 14;

/**
 * 2D 평면도(WebGL 이 없거나 사용자가 고른 경우). 3D 와 같은 배치(lib/twin)를 위에서 본 모양.
 * 트레이 이동은 CSS transition(줄인 동작 설정이면 globals.css 에서 끔). 설비는 색 + 아이콘 + 글자.
 */
export default function Twin2D({ twin }: { twin: Twin }) {
  const layout = layoutLine(twin.equipment);
  const { minX, maxX, minZ, maxZ } = layout.bounds;
  const pad = 1.2;
  const w = (maxX - minX + pad * 2) * PX;
  const h = (maxZ - minZ + pad * 2) * PX;
  const sx = (x: number) => (x - minX + pad) * PX;
  const sz = (z: number) => (z - minZ + pad) * PX;
  // 위에서 본 평면도라 3D 의 쌓기 대신 글자 아래 줄에 나란히(글자를 가리지 않게). 넘치면 반 칸씩 겹쳐 쌓는다.
  const zoneOfTray = placeTrays(twin.trays, layout);
  const seen = new Map<string, number>();
  const pos2d = new Map<string, { x: number; y: number }>();
  for (const t of [...twin.trays].sort((a, b) => a.trayId.localeCompare(b.trayId))) {
    const zid = zoneOfTray.get(t.trayId)!.zone;
    const z = layout.zones.get(zid)!;
    const i = seen.get(zid) ?? 0;
    seen.set(zid, i + 1);
    const top = z.kind === "equipment" ? 40 : 24;
    const cols = Math.max(1, Math.floor((z.w * PX - 8) / (TRAY + 3)));
    const rows = Math.max(1, Math.floor((z.d * PX - top - 4) / (TRAY + 3)));
    const k = i % (cols * rows);
    const layer = Math.floor(i / (cols * rows));
    pos2d.set(t.trayId, {
      x: sx(z.x - z.w / 2) + 5 + (k % cols) * (TRAY + 3) + layer * 4,
      y: sz(z.z - z.d / 2) + top + Math.floor(k / cols) * (TRAY + 3) - layer * 4,
    });
  }
  const eqById = new Map(twin.equipment.map((e) => [e.id, e]));
  return (
    <svg className="twin-2d" data-testid="twin-2d" viewBox={`0 0 ${w} ${h}`} role="img"
      aria-label={`라인 평면도: 설비 ${layout.zones.size - 2}대, 트레이 ${twin.trays.length}개. 자세한 내용은 표 보기.`}>
      {[...layout.zones.values()].map((z) => {
        const e = eqById.get(z.id);
        const tone = e ? equipmentTone(e) : "neutral";
        const m = e ? stateMeta(e.state) : null;
        return (
          <g key={z.id} data-testid={`twin2d-${z.id}`}>
            <rect x={sx(z.x - z.w / 2)} y={sz(z.z - z.d / 2)} width={z.w * PX} height={z.d * PX} rx={6}
              fill={e ? "var(--surface)" : "var(--neutral-fill)"} stroke={e ? TONE_HEX[tone] : "var(--axis)"} strokeWidth={e ? 3 : 1} />
            <text x={sx(z.x - z.w / 2) + 6} y={sz(z.z - z.d / 2) + 16} className="twin-2d-label">{z.label}</text>
            {e && m && (
              <text x={sx(z.x - z.w / 2) + 6} y={sz(z.z - z.d / 2) + 32} className="twin-2d-state">
                {m.icon} {e.communicationStale ? "통신 확인" : m.label}
              </text>
            )}
          </g>
        );
      })}
      {twin.trays.map((t) => {
        const p = pos2d.get(t.trayId)!;
        return (
          <rect key={t.trayId} className={`twin-2d-tray${t.onHold ? " hold" : ""}`} width={TRAY} height={TRAY} rx={3}
            style={{ transform: `translate(${p.x}px, ${p.y}px)` }}>
            <title>{`${t.trayId} · 셀 ${t.cells}${t.onHold ? ` · 보류 ${t.onHold}` : ""}${t.nextOperation ? ` · 다음 ${t.nextOperation}` : ""}`}</title>
          </rect>
        );
      })}
    </svg>
  );
}
