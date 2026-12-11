"use client";
import { api, post } from "@/lib/api";
import { kst } from "@/lib/format";
import type { OutboxMessage, OutboxStats, Reconciliation } from "@/lib/types";
import { Empty, ErrorBox, Loading, Panel, StatTile, StatusBadge, useAction, useLoad } from "@/components/ui";

const TONE: Record<string, "good" | "warning" | "critical" | "neutral"> = { Sent: "good", Pending: "neutral", Failed: "warning", DeadLetter: "critical", Resolved: "neutral" };
const LABEL: Record<string, string> = { Sent: "전송", Pending: "대기", Failed: "재시도 대기", DeadLetter: "실패 큐", Resolved: "해결 처리" };

/** ERP 모니터: 아웃박스(대기·재시도·실패 큐, 막힘 원인), 재처리/해결, 재고 대사. AS-07 ERP 수기 정합 대응. */
export default function ErpPage() {
  const stats = useLoad(() => api<OutboxStats>("/api/v1/erp/outbox/stats"), []);
  const list = useLoad(() => api<OutboxMessage[]>("/api/v1/erp/outbox?take=100"), []);
  const rec = useLoad(() => api<Reconciliation | undefined>("/api/v1/erp/reconciliation/latest"), []);
  const act = useAction();
  const reload = async () => { await Promise.all([stats.reload(), list.reload(), rec.reload()]); };
  const decide = (m: OutboxMessage, what: "requeue" | "resolve") => act.run(async () => {
    const reason = window.prompt(what === "requeue" ? "재처리 사유(원인 조치 내용)" : "해결 처리 사유(ERP 에서 직접 처리한 근거)");
    if (!reason) return;
    await post(`/api/v1/erp/outbox/${m.id}/${what}`, { reason });
    await reload();
  });
  const s = stats.data;
  return (
    <>
      <h1>ERP 모니터</h1>
      <ErrorBox error={act.error ?? stats.error ?? list.error} />
      {s && (
        <div className="stats">
          <StatTile label="대기" value={s.pending} />
          <StatTile label="재시도 대기" value={s.failed} tone={s.failed ? "warning" : undefined} />
          <StatTile label="실패 큐" value={s.deadLetter} tone={s.deadLetter ? "critical" : undefined} testId="kpi-dead" />
          <StatTile label="전송 완료" value={s.sent} />
          <StatTile label="가장 오래된 미전송" value={s.oldestUnsentAge ? s.oldestUnsentAge.split(".")[0] : "-"} />
        </div>
      )}
      <Panel title="아웃박스 (최근 100건)" testId="outbox" actions={<button onClick={() => void reload()}>새로 고침</button>}>
        {!list.data ? <Loading /> : list.data.length === 0 ? <Empty>메시지가 없습니다.</Empty> : (
          <div className="table-wrap"><table>
            <thead><tr><th>#</th><th>유형</th><th>메시지 키</th><th>상태</th><th className="num">시도</th><th>생성</th><th>ERP 응답 / 오류</th><th>조치</th></tr></thead>
            <tbody>{list.data.map((m) => (
              <tr key={m.id} className={m.status === "DeadLetter" ? "row-alert" : ""}>
                <td className="num">{m.seq}</td><td>{m.type === "erp.inventory-movement" ? "재고 이동" : "생산 실적"}</td>
                <td><code className="small">{m.messageKey}</code></td>
                <td><StatusBadge tone={TONE[m.status] ?? "neutral"} icon={m.status === "Sent" ? "✓" : m.status === "DeadLetter" ? "!" : "…"} label={LABEL[m.status] ?? m.status} />
                  {m.blockedBy && <div className="small muted">앞 메시지 실패로 막힘</div>}</td>
                <td className="num">{m.attempts}</td><td>{kst(m.createdAt)}</td>
                <td className="small">{m.ackStatus ?? ""} {m.lastError && <span className="muted">{m.lastError}</span>}</td>
                <td>{m.status === "DeadLetter" && <div className="row">
                  <button className="primary" disabled={act.busy} onClick={() => decide(m, "requeue")}>재처리</button>
                  <button disabled={act.busy} onClick={() => decide(m, "resolve")}>해결 처리</button>
                </div>}</td>
              </tr>))}
            </tbody>
          </table></div>
        )}
      </Panel>
      <Panel title="재고 대사 (MES vs ERP)" testId="reconciliation" actions={
        <button className="primary" disabled={act.busy} onClick={() => act.run(async () => { await post("/api/v1/erp/reconciliation"); await rec.reload(); })}>지금 대사</button>}>
        {!rec.data ? <Empty>대사 결과가 없습니다(매일 KST 07:30 자동 실행).</Empty> : (
          <>
            <p>{kst(rec.data.runAt)} · 일치 {rec.data.ok} · 전송 중 {rec.data.inFlight} · <strong>불일치 {rec.data.mismatch}</strong></p>
            <table>
              <thead><tr><th>품목</th><th>위치</th><th className="num">MES</th><th className="num">ERP</th><th className="num">전송 중</th><th className="num">설명 안 됨</th><th>상태</th></tr></thead>
              <tbody>{rec.data.lines.map((l) => (
                <tr key={l.itemCode + l.location} className={l.status === "MISMATCH" ? "row-alert" : ""}>
                  <td>{l.itemCode}</td><td>{l.location}</td><td className="num">{l.mesQty}</td><td className="num">{l.erpQty}</td>
                  <td className="num">{l.inFlightQty}</td><td className="num">{l.unexplainedQty}</td>
                  <td><StatusBadge tone={l.status === "OK" ? "good" : l.status === "IN_FLIGHT" ? "warning" : "critical"} icon={l.status === "OK" ? "✓" : l.status === "IN_FLIGHT" ? "…" : "!"} label={l.status} /></td>
                </tr>))}
              </tbody>
            </table>
          </>
        )}
      </Panel>
    </>
  );
}
