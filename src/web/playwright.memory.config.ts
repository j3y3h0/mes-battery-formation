import { defineConfig } from "@playwright/test";

// 이미 실행 중인 메모리 데모에만 연결한다. 기본 E2E의 SQLite 서버는 띄우지 않는다.
export default defineConfig({
  testDir: "./e2e",
  testMatch: "**/demo-consistency.spec.ts",
  outputDir: ".next-memory/test-results",
  timeout: 90_000,
  expect: { timeout: 30_000 },
  use: {
    baseURL: "http://127.0.0.1:5300",
    launchOptions: { executablePath: process.env.CHROMIUM_PATH },
  },
});
