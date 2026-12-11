"use client";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { api, post } from "@/lib/api";
import type { DemoUser, Session } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox } from "@/components/ui";

type TokenResponse = { accessToken: string; expiresAt: string; userId: string; roles: string[]; permissions: string[] };

/** 데모 로그인: 역할별 개인 계정 선택(공용 계정 없음, AS-11). 운영은 사내 IdP — docs/API.md */
export default function LoginPage() {
  const [users, setUsers] = useState<DemoUser[]>([]);
  const [error, setError] = useState<unknown>();
  const { setSession } = useSession();
  const router = useRouter();

  useEffect(() => {
    api<DemoUser[]>("/api/v1/auth/demo-users").then((u) => setUsers(u.filter((x) => x.roles.length > 0)), setError);
  }, []);

  const login = async (userId: string) => {
    try {
      const t = await post<TokenResponse>("/api/v1/auth/token", { userId });
      const s: Session = { token: t.accessToken, userId: t.userId, roles: t.roles, permissions: t.permissions, expiresAt: t.expiresAt };
      setSession(s);
      router.replace("/");
    } catch (e) {
      setError(e);
    }
  };

  return (
    <div className="login">
      <h1>화성 MES 로그인</h1>
      <p className="muted">데모 계정을 고르세요. 모든 변경은 고른 개인 계정으로 감사 로그에 남습니다.</p>
      <ErrorBox error={error} />
      <div className="user-list">
        {users.map((u) => (
          <button key={u.userId} onClick={() => login(u.userId)} data-testid={`login-${u.userId}`}>
            <strong>{u.name}</strong>
            <span className="muted small">{u.userId} · {u.roles.join(", ")}</span>
          </button>
        ))}
      </div>
    </div>
  );
}
