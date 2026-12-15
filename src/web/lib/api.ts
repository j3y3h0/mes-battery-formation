import type { Session } from "./types";

export const API_BASE = process.env.NEXT_PUBLIC_MES_API ?? "http://localhost:5000";
const KEY = "mes.session";

/** RFC 7807 ProblemDetails 를 담은 오류. code 는 서버의 DomainException.Code 등(docs/API.md). */
export class ApiError extends Error {
  constructor(public status: number, public code: string | undefined, message: string) {
    super(message);
  }
}

export const SESSION_EXPIRED = "mes:session-expired";

function storedSession(): Session | null {
  if (typeof window === "undefined") return null;
  const raw = window.sessionStorage.getItem(KEY);
  if (!raw) return null;
  try {
    const s = JSON.parse(raw);
    if (typeof s?.token === "string" && s.token) return s as Session;
  } catch {
    // 손상된 탭 저장소는 로그인 화면에서 복구한다.
  }
  saveSession(null);
  return null;
}

export function expireSession(token: string) {
  // 이전 요청의 늦은 401 응답이 새 로그인을 지우지 않도록 한다.
  if (storedSession()?.token !== token) return;
  saveSession(null);
  window.dispatchEvent(new Event(SESSION_EXPIRED));
}

export function loadSession(): Session | null {
  const s = storedSession();
  if (!s || Date.parse(s.expiresAt) > Date.now()) return s;
  expireSession(s.token);
  return null;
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
  if (res.status === 401 && s) expireSession(s.token);
  if (!res.ok) throw await parseProblem(res);
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const post = <T,>(path: string, json?: unknown) => api<T>(path, { method: "POST", json: json ?? {} });
