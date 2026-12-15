import type { NextConfig } from "next";

// 정적 내보내기 가능한 클라이언트 렌더링 앱: 인증 토큰은 브라우저(sessionStorage)에 있고 API 를 직접 호출한다.
const nextConfig: NextConfig = {
  reactStrictMode: true,
  distDir: process.env.NEXT_PUBLIC_MEMORY_DEMO === "true" ? ".next-memory" : ".next",
  poweredByHeader: false,
};

export default nextConfig;
