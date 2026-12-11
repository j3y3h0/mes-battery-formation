"use client";
import { useCallback, useEffect, useState, type ReactNode } from "react";
import { ApiError } from "@/lib/api";
import type { Tone } from "@/lib/equipment";

export function StatusBadge({ tone, icon, label }: { tone: Tone; icon: string; label: string }) {
  return (
    <span className={`badge tone-${tone}`}>
      <span aria-hidden="true" className="badge-icon">{icon}</span>
      {label}
    </span>
  );
}

export function Panel({ title, actions, children, testId }: { title: string; actions?: ReactNode; children: ReactNode; testId?: string }) {
  return (
    <section className="panel" data-testid={testId}>
      <header className="panel-head">
        <h2>{title}</h2>
        {actions && <div className="panel-actions">{actions}</div>}
      </header>
      {children}
    </section>
  );
}

/** KPI 타일: 숫자 하나가 이야기의 전부일 때는 차트 대신 타일(dataviz 원칙). tone 은 상태 의미가 있을 때만. */
export function StatTile({ label, value, note, tone, testId }: { label: string; value: ReactNode; note?: string; tone?: Tone; testId?: string }) {
  return (
    <div className={`stat ${tone ? `stat-${tone}` : ""}`} data-testid={testId}>
      <div className="stat-label">{label}</div>
      <div className="stat-value">{value}</div>
      {note && <div className="stat-note">{note}</div>}
    </div>
  );
}

export function ErrorBox({ error }: { error: unknown }) {
  if (!error) return null;
  const e = error as ApiError;
  return (
    <div role="alert" className="error-box">
      <strong>{e.status ? `오류 ${e.status}` : "오류"}</strong> {e.message}
      {e.code && <code className="muted"> ({e.code})</code>}
    </div>
  );
}

/** 조회 훅: 로딩·오류·재조회. */
export function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  const [data, setData] = useState<T | undefined>();
  const [error, setError] = useState<unknown>();
  const [loading, setLoading] = useState(true);
  const reload = useCallback(() => {
    setLoading(true);
    return load().then((d) => { setData(d); setError(undefined); }, setError).finally(() => setLoading(false));
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);
  useEffect(() => { void reload(); }, [reload]);
  return { data, error, loading, reload, setData };
}

/** 변경 버튼: 진행 중 비활성 + 오류 표시. */
export function useAction() {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>();
  const run = async (f: () => Promise<unknown>) => {
    setBusy(true);
    setError(undefined);
    try {
      await f();
      return true;
    } catch (e) {
      setError(e);
      return false;
    } finally {
      setBusy(false);
    }
  };
  return { busy, error, run };
}

export function Loading() {
  return <p className="muted" aria-live="polite">불러오는 중…</p>;
}

export function Empty({ children }: { children: ReactNode }) {
  return <p className="muted empty">{children}</p>;
}
