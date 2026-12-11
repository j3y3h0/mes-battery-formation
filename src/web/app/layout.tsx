import type { Metadata, Viewport } from "next";
import "./globals.css";
import { SessionProvider } from "@/components/session";
import { AppShell } from "@/components/AppShell";

export const metadata: Metadata = {
  title: "화성 MES (가상 공장)",
  description: "가상 2차전지 화성 공장 MES — 개인 프로젝트",
};
export const viewport: Viewport = { width: "device-width", initialScale: 1 };

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="ko">
      <body>
        <SessionProvider>
          <AppShell>{children}</AppShell>
        </SessionProvider>
        <footer className="disclaimer">개인 프로젝트 / 가상 공장 — 실제 회사·설비 데이터가 아닙니다.</footer>
      </body>
    </html>
  );
}
