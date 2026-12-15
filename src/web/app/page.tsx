"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { API_BASE, api } from "@/lib/api";
import { stateMeta, typeLabel } from "@/lib/equipment";
import { minutesLabel, timeSpanMinutes, kst } from "@/lib/format";
import { applyRealtime, connectShopfloor } from "@/lib/realtime";
import type { Dashboard } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox, Loading, Panel, StatTile, StatusBadge, useLoad } from "@/components/ui";

type DemoDefects = {
  cells: number;
  ng: number;
  baselineCells: number;
  baselineNg: number;
  isSpike: boolean;
  candidates: { dimension: string; value: string; ng: number; cells: number }[];
};

function DemoQuality({ at }: { at: string }) {
  const { data, error } = useLoad(() => api<DemoDefects>("/api/v1/insights/defects"), [at]);
  const equipment = data?.candidates.find(c => c.dimension === "설비");
  return (
    <Panel title={`로컬 더미 · ${process.env.NEXT_PUBLIC_DEMO_LABEL}`} testId="demo-quality">
      <ErrorBox error={error} />
      {data && !error && <div className="row">
        <span>최근 24시간 불량 <strong>{data.ng} / {data.cells}셀</strong></span>
        <span className="muted">직전 7일 {data.baselineNg} / {data.baselineCells}셀</span>
        {data.isSpike && <StatusBadge tone="critical" icon="!" label="불량 급증" />}
        {equipment && <span>불량 집중 설비 {equipment.value} · {equipment.ng} / {equipment.cells}셀</span>}
      </div>}
    </Panel>
  );
}

/** 현황판: 첫 로드는 GET /dashboard, 이후 SignalR 로 갱신(재연결 시 전체 재조회). AS-01 현황 파악 지연 대응. */
export default function DashboardPage() {
  const { session } = useSession();
  const { data, error, loading, reload, setData } = useLoad(() => api<Dashboard>("/api/v1/dashboard"), []);
  const [live, setLive] = useState<"connected" | "reconnecting" | "disconnected">("disconnected");

  useEffect(() => {
    if (!session) return;
    let stop: (() => void) | undefined;
    void connectShopfloor(API_BASE, session.token, (e) => setData((d) => (d ? applyRealtime(d, e) : d)), setLive, () => void reload())
      .then((s) => (stop = s));
    const t = setInterval(() => void reload(), 60_000); // 경과 시간 갱신 + 안전망
    return () => {
      stop?.();
      clearInterval(t);
    };
  }, [session, reload, setData]);

  if (loading && !data) return <Loading />;
  return (
    <>
      <div className="row" style={{ justifyContent: "space-between" }}>
        <h1>현황판 · F1 화성</h1>
        <span className={`live live-${live}`} data-testid="live">
          <span className="live-dot" aria-hidden="true" />
          {live === "connected" ? "실시간 연결" : live === "reconnecting" ? "재연결 중…" : "실시간 끊김(1분 주기 갱신)"}
          {data && <span className="muted"> · {kst(data.at)} 기준</span>}
        </span>
      </div>
      <ErrorBox error={error} />
      {data && (
        <>
          {process.env.NEXT_PUBLIC_MEMORY_DEMO === "true" && <DemoQuality at={data.at} />}
          <div className="stats">
            <StatTile label="공정 중 셀(WIP)" value={data.wipCells.toLocaleString()} testId="kpi-wip" />
            <StatTile label="홀드 셀" value={data.onHoldCells} tone={data.onHoldCells ? "warning" : undefined} />
            <StatTile label="열린 알람" value={data.openAlarms} tone={data.openAlarms ? "critical" : undefined} testId="kpi-alarms" />
            <StatTile label="비가동 사유 미입력" value={data.downtimeNeedingReason}
              note={data.overdueDowntimeReasons ? `기한 지남 ${data.overdueDowntimeReasons}건` : undefined}
              tone={data.overdueDowntimeReasons ? "serious" : undefined} />
            <StatTile label="ERP 미전송 / 실패 큐" value={`${data.outboxUnsent} / ${data.outboxDeadLetter}`}
              tone={data.outboxDeadLetter ? "critical" : undefined} />
          </div>
          <Panel title="설비 상태" testId="equipment-board">
            <div className="eq-grid">
              {data.equipment.map((e) => {
                const m = stateMeta(e.state);
                const tone = e.communicationStale ? "warning" : m.tone;
                return (
                  <article key={e.id} className={`eq-card tone-${tone}`} data-testid={`eq-${e.id}`}>
                    <div className="row" style={{ justifyContent: "space-between" }}>
                      <h3>{e.id}</h3>
                      <StatusBadge tone={tone} icon={e.communicationStale ? "⌁" : m.icon} label={e.communicationStale ? `마지막 기록 · ${m.label}` : m.label} />
                    </div>
                    <div className="eq-meta"><span>{typeLabel(e.type)}</span>{!e.communicationStale && <span>{minutesLabel(timeSpanMinutes(e.inState))} 경과</span>}</div>
                    <div className="eq-meta"><span>{e.loadedRecipe ?? "레시피 없음"}</span><span>사이클 {e.cycleCount}</span></div>
                    {(e.activeAlarms > 0 || e.downtimeNeedingReason > 0 || e.communicationStale) && (
                      <div className="row">
                        {e.activeAlarms > 0 && <Link className="flag flag-critical" href="/alarms">⚠ 알람 {e.activeAlarms}</Link>}
                        {e.downtimeNeedingReason > 0 && <Link className="flag" href="/downtime">✎ 사유 입력 필요</Link>}
                        {e.communicationStale && <span className="flag">⌁ 통신 지연 · 현재 상태 미확인</span>}
                      </div>
                    )}
                  </article>
                );
              })}
            </div>
          </Panel>
        </>
      )}
    </>
  );
}
