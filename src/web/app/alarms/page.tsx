"use client";
import { api, post } from "@/lib/api";
import { severityTone } from "@/lib/equipment";
import { kst } from "@/lib/format";
import { can } from "@/lib/menu";
import type { Alarm } from "@/lib/types";
import { useSession } from "@/components/session";
import { Empty, ErrorBox, Loading, Panel, StatusBadge, useAction, useLoad } from "@/components/ui";

const STATE: Record<string, string> = { Active: "발생", Acknowledged: "확인됨", Cleared: "해제(미확인)" };

/** 알람: 근본 원인만 표시(연쇄 알람은 자식 수로 묶음, ISA-18.2). 확인·조치 기록. AS-05 알람 홍수 대응. */
export default function AlarmsPage() {
  const { session } = useSession();
  const alarms = useLoad(() => api<Alarm[]>("/api/v1/alarms/active"), []);
  const act = useAction();
  const canAck = can(session?.permissions, "AcknowledgeAlarm");
  const canAction = can(session?.permissions, "RecordAlarmAction");
  return (
    <>
      <h1>알람</h1>
      <ErrorBox error={act.error ?? alarms.error} />
      <Panel title="처리할 알람" testId="alarm-list">
        {!alarms.data ? <Loading /> : alarms.data.length === 0 ? <Empty>처리할 알람이 없습니다.</Empty> : (
          <table>
            <thead><tr><th>심각도</th><th>설비</th><th>알람</th><th>상태</th><th>발생</th><th className="num">반복</th><th>확인</th><th>조치</th></tr></thead>
            <tbody>{alarms.data.map((a) => (
              <tr key={a.id}>
                <td><StatusBadge tone={severityTone(a.severity)} icon={a.severity === "Critical" ? "!" : a.severity === "Warning" ? "▲" : "i"} label={a.severity} /></td>
                <td>{a.equipmentId}</td>
                <td><strong>{a.description}</strong><div className="muted small">{a.code}{a.childCount > 0 && ` · 연쇄 ${a.childCount}건 묶음`}</div></td>
                <td>{STATE[a.state] ?? a.state}</td><td>{kst(a.raisedAt)}</td><td className="num">{a.count}</td>
                <td>{a.acknowledgedBy ? <span className="muted">{a.acknowledgedBy}</span> : canAck &&
                  <button className="primary" disabled={act.busy} onClick={() => act.run(async () => { await post(`/api/v1/alarms/${a.id}/ack`); await alarms.reload(); })}>확인</button>}</td>
                <td>{a.actionNote ?? (canAction && <button disabled={act.busy} onClick={() => act.run(async () => {
                  const note = window.prompt("조치 내용");
                  if (!note) return;
                  await post(`/api/v1/alarms/${a.id}/action`, { note });
                  await alarms.reload();
                })}>조치 기록</button>)}</td>
              </tr>))}
            </tbody>
          </table>
        )}
      </Panel>
    </>
  );
}
