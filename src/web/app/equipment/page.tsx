"use client";
import { useState } from "react";
import { api } from "@/lib/api";
import { typeLabel } from "@/lib/equipment";
import { can } from "@/lib/menu";
import type { Dashboard } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox, Loading, Panel, useAction, useLoad } from "@/components/ui";
import { StatusBadge } from "@/components/ui";
import { stateMeta } from "@/lib/equipment";

type Equipment = { id: string; name: string; type: string; lineCode: string; capacity: number; idealCycleMinutes: number; isActive: boolean };

/** 설비 기준정보 + 현재 상태. 이상 사이클 시간 변경은 사유 필수(OEE 성능 분모라 감사 대상). */
export default function EquipmentPage() {
  const { session } = useSession();
  const eq = useLoad(() => Promise.all([api<Equipment[]>("/api/v1/equipment"), api<Dashboard>("/api/v1/dashboard")]), []);
  const [edit, setEdit] = useState<{ id: string; minutes: string; reason: string } | null>(null);
  const act = useAction();
  if (!eq.data) return eq.error ? <ErrorBox error={eq.error} /> : <Loading />;
  const [list, board] = eq.data;
  const editable = can(session?.permissions, "EditMasterData");
  return (
    <>
      <h1>설비</h1>
      <ErrorBox error={act.error} />
      <Panel title={`설비 ${list.length}대`}>
        <div className="table-wrap">
          <table>
            <thead><tr><th>ID</th><th>이름</th><th>유형</th><th>상태</th><th className="num">용량(셀)</th><th className="num">이상 사이클</th><th /></tr></thead>
            <tbody>
              {list.map((e) => {
                const st = board.equipment.find((b) => b.id === e.id);
                const m = stateMeta(st?.state ?? "Idle");
                return (
                  <tr key={e.id}>
                    <td><strong>{e.id}</strong></td><td>{e.name}</td><td>{typeLabel(e.type)}</td>
                    <td><StatusBadge tone={m.tone} icon={m.icon} label={m.label} /></td>
                    <td className="num">{e.capacity}</td>
                    <td className="num">{e.idealCycleMinutes >= 60 ? `${(e.idealCycleMinutes / 60).toFixed(1)}h` : `${e.idealCycleMinutes}분`}</td>
                    <td>{editable && <button onClick={() => setEdit({ id: e.id, minutes: String(e.idealCycleMinutes), reason: "" })}>변경</button>}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </Panel>
      {edit && (
        <Panel title={`${edit.id} 이상 사이클 시간 변경`}>
          <div className="row">
            <label>분<input type="number" value={edit.minutes} onChange={(e) => setEdit({ ...edit, minutes: e.target.value })} /></label>
            <label style={{ flex: 1 }}>사유(필수, 감사 기록)<input value={edit.reason} onChange={(e) => setEdit({ ...edit, reason: e.target.value })} /></label>
            <button className="primary" disabled={act.busy || !edit.reason.trim()} onClick={async () => {
              if (await act.run(() => api(`/api/v1/equipment/${edit.id}/ideal-cycle`, { method: "PUT", json: { minutes: Number(edit.minutes), reason: edit.reason } }))) {
                setEdit(null);
                void eq.reload();
              }
            }}>저장</button>
            <button onClick={() => setEdit(null)}>취소</button>
          </div>
        </Panel>
      )}
    </>
  );
}
