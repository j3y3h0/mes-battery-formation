"use client";
import { api, post } from "@/lib/api";
import { kst } from "@/lib/format";
import { can } from "@/lib/menu";
import type { Recipe, RecipeVersion } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox, Loading, Panel, StatusBadge, useAction, useLoad } from "@/components/ui";

const STATUS: Record<string, { label: string; tone: "good" | "warning" | "neutral" | "serious" }> = {
  Draft: { label: "초안", tone: "neutral" }, PendingApproval: { label: "승인 대기", tone: "warning" },
  Approved: { label: "승인(활성)", tone: "good" }, Superseded: { label: "대체됨", tone: "neutral" }, Rejected: { label: "반려", tone: "serious" },
};

/** 레시피 승인: 작성(설비)·승인(품질) 분리, 이전 승인본과 파라미터 차이를 보여 주고 결정. AS-05 레시피 변경 통제. */
export default function RecipesPage() {
  const { session } = useSession();
  const recipes = useLoad(() => api<Recipe[]>("/api/v1/recipes"), []);
  const act = useAction();
  const canApprove = can(session?.permissions, "ApproveRecipe");
  return (
    <>
      <h1>레시피 승인</h1>
      <ErrorBox error={act.error ?? recipes.error} />
      {!recipes.data ? <Loading /> : recipes.data.map((r) => {
        const active = r.versions.find((v) => v.version === r.activeVersion);
        return (
          <Panel key={r.code} title={`${r.code} · ${r.operationCode} · ${r.itemCode}`} testId={`recipe-${r.code}`}>
            {[...r.versions].sort((a, b) => b.version - a.version).map((v) => (
              <div key={v.version} style={{ borderTop: "1px solid var(--grid)", padding: "10px 0" }}>
                <div className="row" style={{ justifyContent: "space-between" }}>
                  <div className="row">
                    <strong>v{v.version}</strong>
                    <StatusBadge tone={STATUS[v.status]?.tone ?? "neutral"} icon={v.status === "Approved" ? "✓" : v.status === "PendingApproval" ? "…" : "·"} label={STATUS[v.status]?.label ?? v.status} />
                    <span className="muted small">{v.createdBy} · {kst(v.createdAt)} · {v.changeNote}</span>
                    {v.approvedBy && <span className="muted small">승인 {v.approvedBy} {kst(v.approvedAt)}</span>}
                    {v.rejectReason && <span className="small">반려: {v.rejectReason}</span>}
                  </div>
                  {v.status === "PendingApproval" && canApprove && (
                    <div className="row">
                      <button className="primary" disabled={act.busy || v.createdBy === session?.userId} title={v.createdBy === session?.userId ? "작성자는 승인할 수 없습니다" : undefined}
                        onClick={() => act.run(async () => { await post(`/api/v1/recipes/${r.code}/versions/${v.version}/approve`); await recipes.reload(); })}>승인</button>
                      <button className="danger" disabled={act.busy} onClick={() => act.run(async () => {
                        const reason = window.prompt("반려 사유");
                        if (!reason) return;
                        await post(`/api/v1/recipes/${r.code}/versions/${v.version}/reject`, { reason });
                        await recipes.reload();
                      })}>반려</button>
                    </div>
                  )}
                </div>
                {v.status === "PendingApproval" && <ParamDiff current={active} next={v} />}
              </div>
            ))}
          </Panel>
        );
      })}
    </>
  );
}

function ParamDiff({ current, next }: { current?: RecipeVersion; next: RecipeVersion }) {
  return (
    <table className="small" style={{ marginTop: 8 }} data-testid="param-diff">
      <thead><tr><th>파라미터</th><th>단위</th><th className="num">현재 목표</th><th className="num">변경 목표</th><th className="num">하한</th><th className="num">상한</th></tr></thead>
      <tbody>{next.parameters.map((p) => {
        const c = current?.parameters.find((x) => x.name === p.name);
        const changed = !c || c.target !== p.target || c.lower !== p.lower || c.upper !== p.upper;
        return (
          <tr key={p.name} className={changed ? "row-alert" : ""}>
            <td>{changed && <strong aria-label="변경됨">● </strong>}{p.name}</td><td>{p.unit}</td>
            <td className="num">{c?.target ?? "-"}</td><td className="num">{p.target}</td><td className="num">{p.lower}</td><td className="num">{p.upper}</td>
          </tr>
        );
      })}</tbody>
    </table>
  );
}
