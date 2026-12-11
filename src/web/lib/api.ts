import type { Session } from "./types";

export const API_BASE = process.env.NEXT_PUBLIC_MES_API ?? "http://localhost:5000";
const KEY = "mes.session";

/** RFC 7807 ProblemDetails 를 담은 오류. code 는 서버의 DomainException.Code 등(docs/API.md). */
export class ApiError extends Error {
  constructor(public status: number, public code: string | undefined, message: string) {
    super(message);
  }
}

export function loadSession(): Session | null {
  if (typeof window === "undefined") return null;
  const raw = window.sessionStorage.getItem(KEY);
  if (!raw) return null;
  const s = JSON.parse(raw) as Session;
  return new Date(s.expiresAt).getTime() > Date.now() ? s : null;
}

export function saveSession(s: Session | null) {
  if (s) window.sessionStorage.setItem(KEY, JSON.stringify(s));
  else window.sessionStorage.removeItem(KEY);
}

export async function parseProblem(res: Response): Promise<ApiError> {
  let code: string | undefined;
  let msg = `${res.status} ${res.statusText}`;
  try {
    const p = await res.json();
    code = p.code;
    msg = p.detail ?? p.title ?? msg;
  } catch {
    /* 본문 없음 */
  }
  if (res.status === 403 && !code) msg = "권한이 없습니다.";
  return new ApiError(res.status, code, msg);
}

export async function api<T>(path: string, init?: RequestInit & { json?: unknown }): Promise<T> {
  const s = loadSession();
  const headers: Record<string, string> = { Accept: "application/json" };
  if (s) headers.Authorization = `Bearer ${s.token}`;
  if (init?.json !== undefined) headers["Content-Type"] = "application/json";
  const res = await fetch(API_BASE + path, {
    ...init,
    headers: { ...headers, ...(init?.headers as Record<string, string> | undefined) },
    body: init?.json !== undefined ? JSON.stringify(init.json) : init?.body,
  });
  if (res.status === 401 && typeof window !== "undefined") {
    saveSession(null);
    window.location.href = "/login";
  }
  if (!res.ok) throw await parseProblem(res);
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const post = <T,>(path: string, json?: unknown) => api<T>(path, { method: "POST", json: json ?? {} });
