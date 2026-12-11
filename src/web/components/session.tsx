"use client";
import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { loadSession, saveSession } from "@/lib/api";
import type { Session } from "@/lib/types";

type Ctx = { session: Session | null; ready: boolean; setSession: (s: Session | null) => void };
const SessionContext = createContext<Ctx>({ session: null, ready: false, setSession: () => {} });

export function SessionProvider({ children }: { children: ReactNode }) {
  const [session, set] = useState<Session | null>(null);
  const [ready, setReady] = useState(false);
  useEffect(() => {
    set(loadSession());
    setReady(true);
  }, []);
  const setSession = (s: Session | null) => {
    saveSession(s);
    set(s);
  };
  return <SessionContext.Provider value={{ session, ready, setSession }}>{children}</SessionContext.Provider>;
}

export const useSession = () => useContext(SessionContext);
