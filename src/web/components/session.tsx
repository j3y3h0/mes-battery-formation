"use client";
import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { expireSession, loadSession, saveSession, SESSION_EXPIRED } from "@/lib/api";
import type { Session } from "@/lib/types";

type Ctx = { session: Session | null; ready: boolean; setSession: (s: Session | null) => void };
const SessionContext = createContext<Ctx>({ session: null, ready: false, setSession: () => {} });

export function SessionProvider({ children }: { children: ReactNode }) {
  const [session, set] = useState<Session | null>(null);
  const [ready, setReady] = useState(false);
  useEffect(() => {
    set(loadSession());
    setReady(true);
    const clear = () => set(null);
    window.addEventListener(SESSION_EXPIRED, clear);
    return () => window.removeEventListener(SESSION_EXPIRED, clear);
  }, []);
  useEffect(() => {
    if (!session) return;
    const expires = Date.parse(session.expiresAt);
    let timer: number;
    const check = () => {
      window.clearTimeout(timer);
      const remaining = expires - Date.now();
      if (remaining > 0) timer = window.setTimeout(check, Math.min(remaining, 2147483647));
      else expireSession(session.token);
    };
    check();
    document.addEventListener("visibilitychange", check);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener("visibilitychange", check);
    };
  }, [session]);
  const setSession = (s: Session | null) => {
    saveSession(s);
    set(s);
  };
  return <SessionContext.Provider value={{ session, ready, setSession }}>{children}</SessionContext.Provider>;
}

export const useSession = () => useContext(SessionContext);
