"use client";
import { useState } from "react";
import { api, post } from "@/lib/api";
import { capabilityTone, paretoRows } from "@/lib/chart";
import { kst, minutesLabel, pct } from "@/lib/format";
import { can } from "@/lib/menu";
import type { Capability, HoldRecommendation, Oee, ParetoItem, SpcChart } from "@/lib/types";
import { CapabilityHistogram, OeeBars, ParetoBars, XbarChart } from "@/components/charts";
import { useSession } from "@/components/session";
import { Empty, ErrorBox, Loading, Panel, StatTile, StatusBadge, useAction, useLoad } from "@/components/ui";

const DAY = 86_400_000;

/** OEE(현재 교대) · SPC X̄ 관리도 + 홀드 권고 · 비가동 파레토(7일). 각 차트 아래 표 = 접근성용 표 보기. */
export default function PerformancePage() {
  const { session } = useSession();
  const oee = useLoad(() => api<Oee[]>("/api/v1/oee/current"), []);
  const chars = useLoad(() => api<string[]>("/api/v1/spc/characteristics"), []);
  const [code, setCode] = useState("IR@OCV-01");
  const spc = useLoad(() => api<SpcChart>(`/api/v1/spc/charts/${encodeURIComponent(code)}?last=60`), [code]);
  const cap = useLoad(() => api<Capability>(`/api/v1/spc/charts/${encodeURIComponent(code)}/capability?last=50`), [code]);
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
      <ErrorBox error={oee.error ?? spc.error ?? cap.error ?? pareto.error ?? act.error} />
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
        <h3>공정능력 (최근 부분군 50개)</h3>
        {!cap.data ? <Loading /> : <CapabilityView cap={cap.data} />}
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

const specLabel = (c: Capability) =>
  c.lsl !== null && c.usl !== null ? `${c.lsl} ~ ${c.usl}` : c.usl !== null ? `≤ ${c.usl}` : c.lsl !== null ? `≥ ${c.lsl}` : "없음";
const idx = (v: number | null) => (v === null ? "-" : v.toFixed(2));

/** Cpk 카드 + 히스토그램. 관리 상태(위 관리도)와 별개로 "규격을 얼마나 여유 있게 만족하나". 해석 주의는 문구로 붙인다. */
function CapabilityView({ cap }: { cap: Capability }) {
  return (
    <div data-testid="capability">
      <div className="stats">
        <StatTile label="Cpk (군내 σ)" value={idx(cap.cpk)} tone={capabilityTone(cap.cpk)} testId="cpk"
          note={cap.cpk === null ? "부분군 부족" : cap.cpk >= 1.33 ? "✓ 양호(≥ 1.33)" : cap.cpk >= 1 ? "△ 주의(1.00~1.33)" : "✕ 부족(< 1.00)"} />
        <StatTile label="Ppk (전체 σ)" value={idx(cap.ppk)} note="부분군 사이 변동 포함" />
        <StatTile label="Cp · Pp" value={cap.cp === null && cap.pp === null ? "해당 없음" : `${idx(cap.cp)} · ${idx(cap.pp)}`} note={cap.lsl === null || cap.usl === null ? "단측 규격 — 산포 지수 없음" : "양측 규격"} />
        <StatTile label="정규성 (Anderson-Darling)" value={cap.a2Adjusted === null ? "-" : cap.a2Adjusted.toFixed(3)}
          note={cap.a2Adjusted === null ? "-" : cap.normalityRejected ? "✕ 비정규(A²* > 0.752)" : "✓ 기각 안 됨(A²* ≤ 0.752)"} tone={cap.normalityRejected ? "warning" : undefined} />
      </div>
      {cap.bins.length > 0 && <CapabilityHistogram cap={cap} />}
      <p className="muted small">규격 {specLabel(cap)} ({cap.specBasis}) · 부분군 {cap.subgroups}개 · 값 {cap.n}개
        {cap.sigmaWithin !== null && cap.sigmaOverall !== null && ` · σ 군내 ${cap.sigmaWithin.toPrecision(3)} / 전체 ${cap.sigmaOverall.toPrecision(3)}`}</p>
      {cap.warnings.length > 0 && <ul className="small" data-testid="capability-warnings">{cap.warnings.map((w) => <li key={w}>⚠ {w}</li>)}</ul>}
    </div>
  );
}
