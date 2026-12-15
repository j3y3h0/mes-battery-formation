"use client";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { api, post } from "@/lib/api";
import type { DemoUser, Session } from "@/lib/types";
import { useSession } from "@/components/session";
import { ErrorBox } from "@/components/ui";

type DemoMode = { readOnly: boolean; guestUserId: string };
type TokenResponse = { accessToken: string; expiresAt: string; userId: string; roles: string[]; permissions: string[] };

/** 데모 로그인: 역할별 개인 계정 선택(공용 계정 없음, AS-11). 운영은 사내 IdP — docs/API.md */
export default function LoginPage() {
  const [users, setUsers] = useState<DemoUser[]>([]);
  const [error, setError] = useState<unknown>();
  const [mode, setMode] = useState<DemoMode>();
  const { setSession } = useSession();
  const router = useRouter();

  useEffect(() => {
    api<DemoUser[]>("/api/v1/auth/demo-users").then((u) => setUsers(u.filter((x) => x.roles.length > 0)), setError);
    api<DemoMode>("/api/v1/demo/mode").then(setMode, () => setMode(undefined)); // 모드 조회 실패 = 일반 데모로 본다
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
      {process.env.NEXT_PUBLIC_MEMORY_DEMO === "true" && <p><strong>로컬 더미 · {process.env.NEXT_PUBLIC_DEMO_LABEL}</strong> · 가상 데이터만 사용하며 종료하면 변경 사항이 사라집니다.</p>}
      <p className="muted">데모 계정을 고르세요. 모든 변경은 고른 개인 계정으로 감사 로그에 남습니다.</p>
      <ErrorBox error={error} />
      {mode?.readOnly && (
        <div className="guest" data-testid="read-only-demo">
          <button className="primary" onClick={() => login(mode.guestUserId)} data-testid="login-guest">게스트로 둘러보기</button>
          <p className="muted small">공개 데모는 <strong>읽기 전용</strong>입니다. 조회만 할 수 있고, 저장·승인 같은 쓰기는 거절됩니다. 가상 라인은 계속 돌아갑니다.</p>
        </div>
      )}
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
