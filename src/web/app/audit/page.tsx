"use client";
import { useState } from "react";
import { api } from "@/lib/api";
import { kst } from "@/lib/format";
import type { Audit, Paged } from "@/lib/types";
import { Empty, ErrorBox, Loading, Panel, useLoad } from "@/components/ui";

/** 감사 로그: 누가·언제·무엇을·전후 값·사유. AS-11 공용 계정·수정 이력 없음 대응. */
export default function AuditPage() {
  const [f, setF] = useState({ entityType: "", entityKey: "", actor: "" });
  const [q, setQ] = useState(f);
  const [page, setPage] = useState(1);
  const data = useLoad(() => {
    const p = new URLSearchParams(Object.entries(q).filter(([, v]) => v.trim()));
    p.set("page", String(page));
    p.set("pageSize", "50");
    return api<Paged<Audit>>(`/api/v1/audit?${p}`);
  }, [q, page]);
  return (
    <>
      <h1>감사 로그</h1>
      <Panel title="검색">
        <form className="row" onSubmit={(e) => { e.preventDefault(); setPage(1); setQ(f); }}>
          <label>대상 유형<input value={f.entityType} onChange={(e) => setF({ ...f, entityType: e.target.value })} placeholder="WorkOrder" /></label>
          <label>대상 키<input value={f.entityKey} onChange={(e) => setF({ ...f, entityKey: e.target.value })} /></label>
          <label>사용자<input value={f.actor} onChange={(e) => setF({ ...f, actor: e.target.value })} placeholder="qa.lee" /></label>
          <button className="primary">검색</button>
        </form>
      </Panel>
      <ErrorBox error={data.error} />
      <Panel title={data.data ? `${data.data.total.toLocaleString()}건` : "결과"} testId="audit-table">
        {!data.data ? <Loading /> : data.data.items.length === 0 ? <Empty>결과가 없습니다.</Empty> : (
          <>
            <div className="table-wrap"><table>
              <thead><tr><th>시각</th><th>사용자</th><th>대상</th><th>동작</th><th>바뀐 항목</th><th>사유</th></tr></thead>
              <tbody>{data.data.items.map((a) => (
                <tr key={a.id}><td>{kst(a.at)}</td><td>{a.actor}</td><td>{a.entityType} <strong>{a.entityKey}</strong></td><td>{a.action}</td>
                  <td title={`전: ${a.beforeJson ?? "-"}\n후: ${a.afterJson ?? "-"}`}>{a.changedFields || "-"}</td><td>{a.reason ?? "-"}</td></tr>))}
              </tbody>
            </table></div>
            <div className="row" style={{ marginTop: 8 }}>
              <button disabled={page <= 1} onClick={() => setPage(page - 1)}>이전</button>
              <span className="muted">{page} / {Math.max(1, Math.ceil(data.data.total / 50))}</span>
              <button disabled={page * 50 >= data.data.total} onClick={() => setPage(page + 1)}>다음</button>
            </div>
          </>
        )}
      </Panel>
    </>
  );
}
