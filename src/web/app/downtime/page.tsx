"use client";
import { useState } from "react";
import { api, post } from "@/lib/api";
import { kst, minutesLabel } from "@/lib/format";
import { can } from "@/lib/menu";
import type { Downtime, ReasonCode } from "@/lib/types";
import { useSession } from "@/components/session";
import { Empty, ErrorBox, Loading, Panel, StatusBadge, useAction, useLoad } from "@/components/ui";

/** 비가동 사유 입력: 기한(기본 30분) 안에 표준 코드로. 기한 지남은 강조. AS-02 수기 비가동 사유 대응. */
export default function DowntimePage() {
  const { session } = useSession();
  const pending = useLoad(() => api<Downtime[]>("/api/v1/downtime/pending"), []);
  const codes = useLoad(() => api<ReasonCode[]>("/api/v1/reason-codes?category=Downtime"), []);
  const [pick, setPick] = useState<Record<string, string>>({});
  const act = useAction();
  const canRecord = can(session?.permissions, "RecordDowntimeReason");
  return (
    <>
      <h1>비가동</h1>
      <ErrorBox error={act.error ?? pending.error} />
      <Panel title="사유 입력 대기" testId="downtime-pending">
        {!pending.data ? <Loading /> : pending.data.length === 0 ? <Empty>입력할 비가동이 없습니다.</Empty> : (
          <table>
            <thead><tr><th>설비</th><th>원인 상태</th><th>시작</th><th className="num">지속</th><th>기한</th><th>사유</th></tr></thead>
            <tbody>{pending.data.map((d) => (
              <tr key={d.id} className={d.isOverdue ? "row-alert" : ""}>
                <td><strong>{d.equipmentId}</strong></td><td>{d.cause}</td><td>{kst(d.startedAt)}</td>
                <td className="num">{minutesLabel(d.durationMinutes)}{!d.endedAt && <span className="muted small"> (진행 중)</span>}</td>
                <td>{d.isOverdue ? <StatusBadge tone="serious" icon="!" label={`기한 지남 ${kst(d.dueAt, false)}`} /> : kst(d.dueAt, false)}</td>
                <td>{canRecord ? (
                  <div className="row">
                    <select value={pick[d.id] ?? ""} onChange={(e) => setPick({ ...pick, [d.id]: e.target.value })} aria-label={`${d.equipmentId} 비가동 사유`}>
                      <option value="">사유 선택…</option>
                      {codes.data?.map((c) => <option key={c.code} value={c.code}>{c.name}{c.isPlanned ? " (계획)" : ""}</option>)}
                    </select>
                    <button className="primary" disabled={act.busy || !pick[d.id]} onClick={() => act.run(async () => {
                      await post(`/api/v1/downtime/${d.id}/reason`, { reasonCode: pick[d.id], comment: null });
                      await pending.reload();
                    })}>저장</button>
                  </div>) : <span className="muted">입력 권한 없음</span>}</td>
              </tr>))}
            </tbody>
          </table>
        )}
      </Panel>
    </>
  );
}
