"use client";
import { useState } from "react";
import { api } from "@/lib/api";
import { kst, measure } from "@/lib/format";
import type { CellTrace } from "@/lib/types";
import { Empty, ErrorBox, Panel, useAction } from "@/components/ui";

const OPS: Record<string, string> = { FORMATION: "화성", AGING: "에이징", DEGAS: "디개싱", OCV_IR: "OCV/IR", GRADING: "그레이딩" };

/** 역추적(셀 → 설비·레시피·트레이) + 정방향 추적(조건 → 영향 셀 목록). AS-04 리콜 범위 산정 지연 대응. */
export default function TracePage() {
  const [cellId, setCellId] = useState("");
  const [trace, setTrace] = useState<CellTrace | null>(null);
  const [fwd, setFwd] = useState({ equipmentId: "", recipeCode: "", recipeVersion: "", trayId: "" });
  const [cells, setCells] = useState<string[] | null>(null);
  const a = useAction();
  const b = useAction();

  const back = (id: string) => a.run(async () => {
    setCellId(id);
    setTrace(await api<CellTrace>(`/api/v1/cells/${encodeURIComponent(id.trim())}/trace`));
  });
  const forward = () => b.run(async () => {
    const q = new URLSearchParams(Object.entries(fwd).filter(([, v]) => v.trim()));
    setCells(await api<string[]>(`/api/v1/trace/forward?${q}`));
  });

  return (
    <>
      <h1>역추적</h1>
      <Panel title="셀 역추적 (셀 → 공정 이력)">
        <form className="row" onSubmit={(e) => { e.preventDefault(); void back(cellId); }}>
          <label style={{ flex: 1 }}>셀 ID(스캔 가능)<input value={cellId} onChange={(e) => setCellId(e.target.value)} placeholder="예: CD01000001" data-testid="cell-input" autoFocus /></label>
          <button className="primary" disabled={a.busy || !cellId.trim()}>조회</button>
        </form>
        <ErrorBox error={a.error} />
        {trace && (
          <div data-testid="trace-result" style={{ marginTop: 12 }}>
            <dl className="kv">
              <dt>상태</dt><dd>{trace.cell.status}{trace.cell.isOnHold && <strong> · 홀드({trace.cell.holdReason})</strong>}</dd>
              <dt>등급</dt><dd>{trace.cell.grade ?? "-"} {trace.cell.gradingCriteriaVersion && <span className="muted">({trace.cell.gradingCriteriaVersion})</span>}</dd>
              <dt>작업지시</dt><dd>{trace.cell.workOrderNo}</dd>
              {trace.measurement && <><dt>측정</dt><dd>용량 {measure(trace.measurement.capacityAh, 2)}Ah · OCV {measure(trace.measurement.ocv1V, 4)}V · IR {measure(trace.measurement.irMilliOhm, 3)}mΩ</dd></>}
            </dl>
            <h3>공정 이력</h3>
            <div className="steps">
              {trace.steps.map((s, i) => (
                <div className="step" key={i}>
                  <strong>{OPS[s.operationCode] ?? s.operationCode}</strong>
                  <div>{s.equipmentId ?? "-"} {s.trayId && <span className="muted">· {s.trayId}{s.slot ? `#${s.slot}` : ""}</span>}</div>
                  {s.recipeCode && <div className="small">{s.recipeCode} v{s.recipeVersion}</div>}
                  <div className="muted small">{kst(s.startedAt)} → {kst(s.completedAt)}</div>
                </div>
              ))}
            </div>
            {trace.formationTrayMates.length > 0 && (
              <p className="muted">같은 화성 트레이 동료 셀 {trace.formationTrayMates.length}개 — 설비 이상 시 함께 확인 대상.
                {" "}<button className="link" onClick={() => setFwd({ ...fwd, trayId: trace.steps[0]?.trayId ?? "" })}>정방향 추적 조건에 트레이 넣기</button></p>
            )}
          </div>
        )}
      </Panel>
      <Panel title="정방향 추적 (조건 → 영향 셀)">
        <form className="row" onSubmit={(e) => { e.preventDefault(); void forward(); }}>
          <label>설비<input value={fwd.equipmentId} onChange={(e) => setFwd({ ...fwd, equipmentId: e.target.value })} placeholder="CHG-03" data-testid="fwd-equipment" /></label>
          <label>레시피<input value={fwd.recipeCode} onChange={(e) => setFwd({ ...fwd, recipeCode: e.target.value })} placeholder="RCP-FORM-P55" /></label>
          <label>버전<input value={fwd.recipeVersion} onChange={(e) => setFwd({ ...fwd, recipeVersion: e.target.value })} style={{ width: 70 }} /></label>
          <label>트레이<input value={fwd.trayId} onChange={(e) => setFwd({ ...fwd, trayId: e.target.value })} /></label>
          <button className="primary" disabled={b.busy}>추적</button>
        </form>
        <ErrorBox error={b.error} />
        {cells && (cells.length === 0 ? <Empty>조건에 맞는 셀이 없습니다.</Empty> : (
          <div data-testid="forward-result">
            <p><strong>{cells.length.toLocaleString()}개</strong> 셀 <button className="link" onClick={() => navigator.clipboard?.writeText(cells.join("\n"))}>목록 복사</button></p>
            <div className="row small">{cells.slice(0, 64).map((c) => <button key={c} className="link" onClick={() => back(c)}>{c}</button>)}{cells.length > 64 && <span className="muted">… 외 {cells.length - 64}</span>}</div>
          </div>
        ))}
      </Panel>
    </>
  );
}
