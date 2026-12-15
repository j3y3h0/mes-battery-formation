"use client";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, type ReactNode } from "react";
import { visibleMenu } from "@/lib/menu";
import { useSession } from "./session";
import { Copilot } from "./Copilot";

export function AppShell({ children }: { children: ReactNode }) {
  const { session, ready, setSession } = useSession();
  const path = usePathname();
  const router = useRouter();
  const isLogin = path === "/login";

  useEffect(() => {
    if (ready && !session && !isLogin) router.replace("/login");
  }, [ready, session, isLogin, router]);

  if (isLogin) return <>{children}</>;
  if (!ready || !session) return null;

  return (
    <div className="shell">
      <aside className="nav" aria-label="주 메뉴">
        <div className="brand">
          <strong>화성 MES</strong>
          <span className="muted small">F1 · 가상 공장</span>
        </div>
        {process.env.NEXT_PUBLIC_COPILOT_ENABLED === "true" && <Copilot key={session.token} token={session.token} />}
        <nav>
          {visibleMenu(session.permissions).map((m) => (
            <Link key={m.href} href={m.href} className={path === m.href ? "active" : ""} aria-current={path === m.href ? "page" : undefined}>
              {m.label}
            </Link>
          ))}
        </nav>
        <div className="nav-foot">
          {process.env.NEXT_PUBLIC_MEMORY_DEMO === "true" && <strong>로컬 더미 · 임시 데이터</strong>}
          <div data-testid="current-user">{session.userId}</div>
          <div className="muted small">{session.roles.join(", ")}</div>
          <button className="link" onClick={() => { setSession(null); router.replace("/login"); }}>로그아웃</button>
        </div>
      </aside>
      <main className="content">{children}</main>
    </div>
  );
}
