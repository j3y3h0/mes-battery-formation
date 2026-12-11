"use client";
import { api, post } from "@/lib/api";
import { kst, pct } from "@/lib/format";
import type { TerminalFleetStats, TerminalRelease, TerminalStatus } from "@/lib/types";
import { Empty, ErrorBox, Loading, Panel, StatTile, StatusBadge, useAction, useLoad } from "@/components/ui";

const DECISION: Record<string, { tone: "good" | "warning" | "critical"; icon: string; label: string }> = {
  UpToDate: { tone: "good", icon: "✓", label: "최신/현행" },
  Optional: { tone: "warning", icon: "↑", label: "업데이트 가능" },
  Required: { tone: "critical", icon: "!", label: "필수 업데이트" },
};

/** 단말 배포(31단계, AS-08): 구버전 단말 비율, 단말별 버전·체크인, 배포(단계 비율·최소 버전·회수). 서버 규칙이 최종. */
export default function TerminalsPage() {
  const stats = useLoad(() => api<TerminalFleetStats>("/api/v1/terminals/stats"), []);
  const list = useLoad(() => api<TerminalStatus[]>("/api/v1/terminals"), []);
  const rel = useLoad(() => api<TerminalRelease[]>("/api/v1/terminals/releases"), []);
  const act = useAction();
  const reload = async () => { await Promise.all([stats.reload(), list.reload(), rel.reload()]); };
  const promote = (r: TerminalRelease) => act.run(async () => {
    const p = window.prompt(`${r.version} 배포 비율(1~100%) — 이전 버전으로 되돌리는 롤백도 여기서`, r.isLatest ? String(r.rolloutPercent) : "10");
    if (!p) return;
    const reason = window.prompt("사유");
    if (!reason) return;
    await post(`/api/v1/terminals/releases/${r.version}/promote`, { rolloutPercent: Number(p), reason });
    await reload();
  });
  const decide = (r: TerminalRelease, what: "minimum" | "withdraw") => act.run(async () => {
    const reason = window.prompt(what === "minimum" ? `${r.version} 미만 단말을 차단합니다. 사유` : `${r.version} 회수 — 이 버전 단말은 필수 업데이트. 사유`);
    if (!reason) return;
    await post(`/api/v1/terminals/releases/${r.version}/${what}`, { reason });
    await reload();
  });
  const s = stats.data;
  return (
    <>
      <h1>단말 배포</h1>
      <ErrorBox error={act.error ?? stats.error ?? list.error ?? rel.error} />
      {s && (
        <div className="stats">
          <StatTile label="구버전 단말 비율" value={s.outdatedRatio == null ? "-" : pct(s.outdatedRatio)} note={`활성 ${s.active}대 중 ${s.outdated}대 (AS-08)`}
            tone={s.outdated ? "warning" : "good"} testId="kpi-outdated" />
          <StatTile label="필수 업데이트 대상" value={s.requiredUpdate} tone={s.requiredUpdate ? "critical" : undefined} />
          <StatTile label="최신 버전" value={s.latestVersion} note={`배포 비율 ${s.latestRolloutPercent}%`} />
          <StatTile label="최소 버전" value={s.minimumVersion} note="미만이면 실행 차단" />
          <StatTile label="설정 미반영" value={s.configPending} note="다음 체크인 때 적용" />
        </div>
      )}
      <Panel title="단말" testId="terminals" actions={<button onClick={() => void reload()}>새로 고침</button>}>
        {!list.data ? <Loading /> : list.data.length === 0 ? <Empty>등록된 단말이 없습니다.</Empty> : (
          <div className="table-wrap"><table>
            <thead><tr><th>단말</th><th>설비</th><th>버전</th><th>판정</th><th>마지막 체크인</th><th>사용자</th><th className="num">설정</th></tr></thead>
            <tbody>{list.data.map((t) => {
              const d = t.decision ? DECISION[t.decision] : undefined;
              return (
                <tr key={t.terminalId} className={t.decision === "Required" ? "row-alert" : ""}>
                  <td>{t.terminalId}<div className="small muted">{t.description}</div></td>
                  <td>{t.equipmentId ?? "-"}</td>
                  <td>{t.version ?? "-"}</td>
                  <td>{d ? <StatusBadge tone={d.tone} icon={d.icon} label={d.label} /> : <span className="muted">체크인 없음</span>}
                    {!t.isActive && t.version && <div className="small muted">7일 넘게 미접속</div>}</td>
                  <td>{t.lastSeenAt ? kst(t.lastSeenAt) : "-"}</td>
                  <td>{t.userId ?? "-"}</td>
                  <td className="num">v{t.configVersion}{t.configPending && <div className="small muted">미반영</div>}</td>
                </tr>);
            })}</tbody>
          </table></div>
        )}
      </Panel>
      <Panel title="배포 버전" testId="releases">
        {!rel.data ? <Loading /> : (
          <table>
            <thead><tr><th>버전</th><th>상태</th><th className="num">설치 단말</th><th>배포일</th><th>변경 내용</th><th>조치</th></tr></thead>
            <tbody>{rel.data.map((r) => (
              <tr key={r.version}>
                <td><strong>{r.version}</strong></td>
                <td><div className="row">
                  {r.isLatest && <StatusBadge tone="good" icon="★" label={`최신 ${r.rolloutPercent}%`} />}
                  {r.isMinimum && <StatusBadge tone="neutral" icon="▼" label="최소" />}
                  {r.isWithdrawn && <StatusBadge tone="critical" icon="✕" label="회수" />}
                </div></td>
                <td className="num">{r.installed}</td><td>{kst(r.releasedAt)}</td><td className="small">{r.releaseNotes}</td>
                <td>{!r.isWithdrawn && <div className="row">
                  <button className="primary" disabled={act.busy} onClick={() => promote(r)}>{r.isLatest ? "비율 변경" : "최신으로"}</button>
                  {!r.isMinimum && <button disabled={act.busy} onClick={() => decide(r, "minimum")}>최소로</button>}
                  {!r.isLatest && !r.isMinimum && <button disabled={act.busy} onClick={() => decide(r, "withdraw")}>회수</button>}
                </div>}</td>
              </tr>))}
            </tbody>
          </table>
        )}
      </Panel>
    </>
  );
}
