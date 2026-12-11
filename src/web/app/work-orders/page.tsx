"use client";
import { useState } from "react";
import { api, post } from "@/lib/api";
import { actionLabel, workOrderLabel } from "@/lib/equipment";
import { kst, pct } from "@/lib/format";
import type { Paged, WorkOrder } from "@/lib/types";
import { Empty, ErrorBox, Loading, Panel, useAction, useLoad } from "@/components/ui";

const STATUSES = ["", "Planned", "Released", "InProgress", "Completed", "Closed", "Cancelled"];
const SIMPLE = ["Release", "Start", "Complete", "Reopen", "Close", "Cancel"];

/** 작업지시: 서버가 준 '가능한 동작(allowedActions)'만 버튼으로 — 상태 머신은 도메인이 결정. */
export default function WorkOrdersPage() {
  const [status, setStatus] = useState("");
  const wos = useLoad(() => api<Paged<WorkOrder>>(`/api/v1/work-orders?pageSize=100${status ? `&status=${status}` : ""}`), [status]);
  const act = useAction();
  const run = (no: string, a: string) => act.run(async () => {
    if (a === "Cancel" && !window.confirm(`${no} 를 취소할까요?`)) return;
    await post(`/api/v1/work-orders/${no}/${a.toLowerCase()}`);
    await wos.reload();
  });
  return (
    <>
      <h1>작업지시</h1>
      <ErrorBox error={act.error ?? wos.error} />
      <Panel title="작업지시 목록" actions={
        <label>상태<select value={status} onChange={(e) => setStatus(e.target.value)} data-testid="wo-status">
          {STATUSES.map((s) => <option key={s} value={s}>{s ? workOrderLabel(s) : "전체"}</option>)}
        </select></label>}>
        {!wos.data ? <Loading /> : wos.data.items.length === 0 ? <Empty>작업지시가 없습니다. ERP 에서 생산오더가 내려오면 자동으로 생깁니다.</Empty> : (
          <div className="table-wrap">
            <table data-testid="wo-table">
              <thead><tr><th>번호</th><th>ERP 오더</th><th>품목</th><th>상태</th><th className="num">계획</th><th className="num">양품</th><th className="num">불량</th><th className="num">진척</th><th>납기</th><th>시작</th><th>동작</th></tr></thead>
              <tbody>
                {wos.data.items.map((w) => (
                  <tr key={w.no}>
                    <td><strong>{w.no}</strong>{w.parentNo && <div className="muted small">분할: {w.parentNo}</div>}</td>
                    <td>{w.erpOrderNo ?? "-"}</td><td>{w.itemCode}</td><td>{workOrderLabel(w.status)}</td>
                    <td className="num">{w.plannedQty.toLocaleString()}</td><td className="num">{w.goodQty.toLocaleString()}</td><td className="num">{w.defectQty}</td>
                    <td className="num">{pct((w.goodQty + w.defectQty) / w.plannedQty, 0)}</td>
                    <td>{w.dueDate}</td><td>{kst(w.startedAt)}</td>
                    <td><div className="row">{w.allowedActions.filter((a) => SIMPLE.includes(a)).map((a) => (
                      <button key={a} disabled={act.busy} className={a === "Cancel" ? "danger" : a === "Complete" ? "primary" : ""} onClick={() => run(w.no, a)}>{actionLabel(a)}</button>
                    ))}</div></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Panel>
    </>
  );
}
