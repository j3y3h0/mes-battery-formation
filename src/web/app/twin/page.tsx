"use client";
import dynamic from "next/dynamic";
import { useEffect, useMemo, useRef, useState } from "react";
import { API_BASE, api } from "@/lib/api";
import { stateMeta, typeLabel } from "@/lib/equipment";
import { kst } from "@/lib/format";
import { applyEquipmentEvent, connectShopfloor } from "@/lib/realtime";
import { BUFFER, INCOMING, layoutLine, shuffleSome, syntheticTrays, trayMoves, zoneLabel, zoneOf } from "@/lib/twin";
import type { Twin } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox, Loading, Panel, StatusBadge, useLoad } from "@/components/ui";
import Twin2D from "@/components/Twin2D";
import { webglAvailable, type FrameReport } from "@/components/Twin3D";

const Twin3D = dynamic(() => import("@/components/Twin3D"), { ssr: false, loading: () => <Loading /> });

type View = "3d" | "2d" | "table";

/**
 * 디지털 트윈(B-5): 충방전기 → 에이징 → OCV → 그레이딩 라인을 3D(three.js)로. 설비 상태는 기존 SignalR 이벤트로 바로 바꾸고,
 * 트레이 위치는 그 이벤트를 받으면 조회를 다시 불러 맞춘다(새 이벤트를 만들지 않음). WebGL 이 없으면 2D, 표 보기는 늘 있다.
 * `?trays=48` = 부하 시험용 가상 트레이(성능 측정 전용, 실데이터 아님).
 */
export default function TwinPage() {
  const { session } = useSession();
  const { data, error, loading, reload, setData } = useLoad(() => api<Twin>("/api/v1/twin"), []);
  const [live, setLive] = useState<"connected" | "reconnecting" | "disconnected">("disconnected");
  const [view, setView] = useState<View | null>(null);
  const [gl, setGl] = useState(true);
  const [reduced, setReduced] = useState(false);
  const [frames, setFrames] = useState<FrameReport | null>(null);
  const [announce, setAnnounce] = useState("");
  const [stress, setStress] = useState(0);
  const [step, setStep] = useState(0);
  const prev = useRef<Twin | undefined>(undefined);

  useEffect(() => {
    const ok = webglAvailable();
    setGl(ok);
    setView((v) => v ?? (ok ? "3d" : "2d"));
    const mq = window.matchMedia("(prefers-reduced-motion: reduce)");
    setReduced(mq.matches);
    const on = () => setReduced(mq.matches);
    mq.addEventListener("change", on);
    const n = Number(new URLSearchParams(window.location.search).get("trays") ?? 0);
    setStress(Number.isFinite(n) ? Math.max(0, Math.min(500, Math.floor(n))) : 0);
    return () => mq.removeEventListener("change", on);
  }, []);

  useEffect(() => {
    if (!session) return;
    let stop: (() => void) | undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const resync = () => { // 이벤트가 몰려 와도 한 번만 다시 조회
      clearTimeout(timer);
      timer = setTimeout(() => void reload(), 400);
    };
    void connectShopfloor(API_BASE, session.token, (e) => {
      setData((d) => (d ? { ...d, equipment: applyEquipmentEvent(d.equipment, e) } : d));
      if (e.type === "equipmentStatusChanged" || e.type === "productionUpdated") resync();
    }, setLive, () => void reload()).then((s) => (stop = s));
    const t = setInterval(() => void reload(), 60_000);
    return () => {
      stop?.();
      clearInterval(t);
      clearTimeout(timer);
    };
  }, [session, reload, setData]);

  // 부하 시험: 2초마다 가상 트레이 일부를 옮김(이동 애니메이션까지 포함한 프레임 측정)
  useEffect(() => {
    if (!stress) return;
    const t = setInterval(() => setStep((s) => s + 1), 2000);
    return () => clearInterval(t);
  }, [stress]);

  const shown = useMemo<Twin | undefined>(() => {
    if (!data) return undefined;
    if (!stress) return data;
    return { ...data, trays: [...data.trays, ...shuffleSome(syntheticTrays(stress, data.equipment), data.equipment, step)] };
  }, [data, stress, step]);

  const layout = useMemo(() => (shown ? layoutLine(shown.equipment) : null), [shown]);

  // 화면 낭독기: 트레이 이동과 설비 상태 변화를 짧게 알린다(가상 트레이 이동은 알리지 않음)
  useEffect(() => {
    if (!data || !layout) return;
    const p = prev.current;
    prev.current = data;
    if (!p) return;
    const moves = trayMoves(p, data, layout).map((m) => `${m.trayId} ${zoneLabel(m.from, layout)} → ${zoneLabel(m.to, layout)}`);
    const states = data.equipment.filter((e) => p.equipment.find((x) => x.id === e.id)?.state !== e.state)
      .map((e) => `${e.id} ${stateMeta(e.state).label}`);
    const text = [...states, ...moves].slice(0, 5).join(", ");
    if (text) setAnnounce(text);
  }, [data, layout]);

  if (loading && !data) return <Loading />;
  const zoneCount = (id: string) => (shown && layout ? shown.trays.filter((t) => zoneOf(t, layout) === id).length : 0);

  return (
    <>
      <div className="row" style={{ justifyContent: "space-between" }}>
        <h1>디지털 트윈 · F1 화성 라인</h1>
        <span className={`live live-${live}`} data-testid="live">
          <span className="live-dot" aria-hidden="true" />
          {live === "connected" ? "실시간 연결" : live === "reconnecting" ? "재연결 중…" : "실시간 끊김(1분 주기 갱신)"}
          {data && <span className="muted"> · {kst(data.at)} 기준</span>}
        </span>
      </div>
      <ErrorBox error={error} />
      <div className="sr-only" aria-live="polite" data-testid="twin-announce">{announce}</div>
      {shown && layout && (
        <Panel title="라인 배치 — 충방전기 → 에이징 → OCV/IR → 그레이딩" testId="twin"
          actions={
            <div className="row" role="group" aria-label="보기 방식">
              <button aria-pressed={view === "3d"} disabled={!gl} onClick={() => setView("3d")} data-testid="view-3d"
                title={gl ? undefined : "이 브라우저는 WebGL 을 쓸 수 없어 3D 를 끕니다"}>3D</button>
              <button aria-pressed={view === "2d"} onClick={() => setView("2d")} data-testid="view-2d">2D 평면도</button>
              <button aria-pressed={view === "table"} onClick={() => setView("table")} data-testid="view-table">표</button>
            </div>
          }>
          {!gl && <p className="muted" data-testid="twin-no-webgl">이 브라우저는 WebGL 을 쓸 수 없어 2D 평면도로 보여 줍니다.</p>}
          {stress > 0 && (
            <p className="flag" data-testid="twin-stress">부하 시험용 가상 트레이 {stress}개를 더해 보여 주는 중(실데이터 아님, 성능 측정 전용)</p>
          )}
          {view === "3d" && gl && (
            <>
              <Twin3D twin={shown} reducedMotion={reduced} onFrames={setFrames} onError={() => { setGl(false); setView("2d"); }} />
              <p className="muted twin-help">
                끌어서 돌리기 · 휠로 확대 · 설비 색은 현황판 상태색(글자 함께 표시) · 노란 트레이 = 보류 셀 포함
                {frames && <span data-testid="twin-fps" data-fps={frames.fps} data-p95={frames.p95Ms} data-ratio={frames.pixelRatio}> · 렌더 {frames.fps} fps(느린 프레임 {frames.p95Ms} ms, 해상도 ×{frames.pixelRatio})</span>}
              </p>
            </>
          )}
          {view === "2d" && <Twin2D twin={shown} />}
          {view === "table" && (
            <div className="table-wrap" data-testid="twin-table">
              <table>
                <caption className="sr-only">공정 순서별 설비 상태와 트레이 수</caption>
                <thead><tr><th>구역</th><th>유형</th><th>상태</th><th className="num">트레이</th><th>트레이 ID</th></tr></thead>
                <tbody>
                  <tr><td>입고</td><td>-</td><td>-</td><td className="num">{zoneCount(INCOMING)}</td><td>{ids(shown, layout, INCOMING)}</td></tr>
                  {[...layout.zones.values()].filter((z) => z.kind === "equipment").map((z) => {
                    const e = shown.equipment.find((x) => x.id === z.id)!;
                    const m = stateMeta(e.state);
                    return (
                      <tr key={z.id} data-testid={`twin-row-${z.id}`}>
                        <td>{z.id}</td><td>{typeLabel(e.type)}</td>
                        <td><StatusBadge tone={m.tone} icon={m.icon} label={e.communicationStale ? `${m.label} · 통신 확인` : m.label} /></td>
                        <td className="num">{zoneCount(z.id)}</td><td>{ids(shown, layout, z.id)}</td>
                      </tr>
                    );
                  })}
                  <tr><td>버퍼</td><td>공정 간 대기</td><td>-</td><td className="num">{zoneCount(BUFFER)}</td><td>{ids(shown, layout, BUFFER)}</td></tr>
                </tbody>
              </table>
            </div>
          )}
        </Panel>
      )}
    </>
  );
}

function ids(t: Twin, layout: ReturnType<typeof layoutLine>, zone: string) {
  const list = t.trays.filter((x) => zoneOf(x, layout) === zone);
  const text = list.slice(0, 6).map((x) => `${x.trayId}${x.onHold ? "(보류)" : ""}`).join(", ");
  return list.length > 6 ? `${text} 외 ${list.length - 6}` : text || "-";
}
