"use client";
import { useState } from "react";
import { api, post } from "@/lib/api";
import { paretoRows } from "@/lib/chart";
import { kst, minutesLabel, pct } from "@/lib/format";
import { can } from "@/lib/menu";
import type { HoldRecommendation, Oee, ParetoItem, SpcChart } from "@/lib/types";
import { OeeBars, ParetoBars, XbarChart } from "@/components/charts";
import { useSession } from "@/components/session";
import { Empty, ErrorBox, Loading, Panel, StatusBadge, useAction, useLoad } from "@/components/ui";

const DAY = 86_400_000;

/** OEE(현재 교대) · SPC X̄ 관리도 + 홀드 권고 · 비가동 파레토(7일). 각 차트 아래 표 = 접근성용 표 보기. */
export default function PerformancePage() {
  const { session } = useSession();
  const oee = useLoad(() => api<Oee[]>("/api/v1/oee/current"), []);
  const chars = useLoad(() => api<string[]>("/api/v1/spc/characteristics"), []);
  const [code, setCode] = useState("IR@OCV-01");
  const spc = useLoad(() => api<SpcChart>(`/api/v1/spc/charts/${encodeURIComponent(code)}?last=60`), [code]);
  const recs = useLoad(() => api<HoldRecommendation[]>("/api/v1/spc/recommendations?openOnly=true"), []);
  const pareto = useLoad(() => {
    const to = new Date(), from = new Date(to.getTime() - 7 * DAY);
    return api<ParetoItem[]>(`/api/v1/downtime/pareto?from=${from.toISOString()}&to=${to.toISOString()}`);
  }, []);
  const act = useAction();
  const canDecide = can(session?.permissions, "HoldRelease");

  const rows = pareto.data ? paretoRows(pareto.data) : [];
  return (
    <>
      <h1>OEE · SPC · 파레토</h1>
      <ErrorBox error={oee.error ?? spc.error ?? pareto.error ?? act.error} />
      <div className="grid-2">
        <Panel title="충방전기 OEE — 현재 교대" testId="oee-panel">
          {!oee.data ? <Loading /> : oee.data.length === 0 ? <Empty>이번 교대 데이터가 없습니다.</Empty> : (
            <>
              <OeeBars rows={oee.data} />
              <table className="small">
                <thead><tr><th>설비</th><th className="num">가동률</th><th className="num">성능</th><th className="num">품질</th><th className="num">OEE</th><th>경고</th></tr></thead>
                <tbody>{oee.data.map((r) => (
                  <tr key={r.equipmentId}><td>{r.equipmentId}</td><td className="num">{pct(r.availability)}</td><td className="num">{pct(r.performance)}</td>
                    <td className="num">{pct(r.quality)}</td><td className="num"><strong>{pct(r.oee)}</strong></td><td className="muted">{r.warnings.join(", ")}</td></tr>))}
                </tbody>
              </table>
              <p className="muted small">교대 {oee.data[0]?.shiftKey} · 계획 시간 = 교대 시작부터 지금까지(계획 정지 제외).</p>
            </>
          )}
        </Panel>
        <Panel title="비가동 파레토 — 최근 7일" testId="pareto-panel">
          {!pareto.data ? <Loading /> : rows.length === 0 ? <Empty>비가동이 없습니다.</Empty> : (
            <>
              <ParetoBars rows={rows.map((r) => ({ key: r.key, name: r.name, minutes: r.minutes, cumulative: r.cumulative }))} />
              <table className="small">
                <thead><tr><th>사유</th><th className="num">시간</th><th className="num">건수</th><th className="num">비중</th><th className="num">누적</th></tr></thead>
                <tbody>{rows.map((r) => (
                  <tr key={r.key}><td>{r.name}</td><td className="num">{minutesLabel(r.minutes)}</td><td className="num">{r.count}</td>
                    <td className="num">{pct(r.share, 0)}</td><td className="num">{pct(r.cumulative, 0)}</td></tr>))}
                </tbody>
              </table>
            </>
          )}
        </Panel>
      </div>
      <Panel title="SPC X̄ 관리도" testId="spc-panel" actions={
        <label>특성<select value={code} onChange={(e) => setCode(e.target.value)}>
          {(chars.data ?? [code]).map((c) => <option key={c}>{c}</option>)}
        </select></label>}>
        {!spc.data ? <Loading /> : spc.data.points.length === 0 ? <Empty>부분군이 없습니다.</Empty> : (
          <>
            <XbarChart chart={spc.data} />
            <p className="muted small">부분군 크기 {spc.data.subgroupSize} · 최근 {spc.data.points.length}개 · 빨간 점 = 관리 이탈(Western Electric 규칙).
              {spc.data.uclX === null && " 관리한계 미설정(기준 구간 20개 이상 필요)."}</p>
          </>
        )}
        <h3>홀드 권고 (사람이 결정 — 자동 홀드 안 함)</h3>
        {!recs.data ? <Loading /> : recs.data.length === 0 ? <Empty>열린 권고가 없습니다.</Empty> : (
          <table data-testid="hold-recs">
            <thead><tr><th>특성</th><th>규칙</th><th>설명</th><th>발생</th><th className="num">영향 셀</th><th>결정</th></tr></thead>
            <tbody>{recs.data.map((r) => (
              <tr key={r.id} className="row-alert">
                <td>{r.characteristicCode}</td><td><StatusBadge tone="critical" icon="!" label={r.rule} /></td><td>{r.description}</td>
                <td>{kst(r.at)}</td><td className="num">{r.affectedCells}</td>
                <td>{canDecide ? (
                  <div className="row">
                    <button className="primary" disabled={act.busy} onClick={() => act.run(async () => { await post(`/api/v1/spc/recommendations/${r.id}/accept`); await recs.reload(); })}>홀드 승인</button>
                    <button disabled={act.busy} onClick={() => act.run(async () => {
                      const reason = window.prompt("기각 사유");
                      if (!reason) return;
                      await post(`/api/v1/spc/recommendations/${r.id}/dismiss`, { reason });
                      await recs.reload();
                    })}>기각</button>
                  </div>) : <span className="muted">품질 권한 필요</span>}</td>
              </tr>))}
            </tbody>
          </table>
        )}
      </Panel>
    </>
  );
}
