import { defineConfig, devices } from "@playwright/test";
import os from "os";
import path from "path";

// E2E: 실제 API(데모 이력 시드, 임시 SQLite) + Next 프로덕션 빌드를 띄워 브라우저로 확인.
// 사전 조건: `npm run build`(NEXT_PUBLIC_MES_API 기본 http://localhost:5000). CAPTURE=1 이면 docs/screenshots 에 캡처 저장.
const dbPath = path.join(os.tmpdir(), `mes-e2e-${process.pid}.db`);
const apiProject = path.resolve(__dirname, "../backend/Mes.Api");

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: false,
  workers: 1, // 같은 API/DB 를 공유하는 시나리오(상태가 이어짐)
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [["list"], ["html", { open: "never" }]] : "list",
  timeout: 60_000,
  use: { baseURL: "http://localhost:3000", trace: "off", locale: "ko-KR", timezoneId: "Asia/Seoul" },
  projects: [
    // 화면 확인·캡처(읽기 전용) → 그다음 데이터를 바꾸는 업무 흐름(같은 DB 를 공유하므로 순서 고정)
    { name: "desktop", use: { ...devices["Desktop Chrome"], viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2 }, testMatch: /screens\.spec\.ts/ },
    { name: "tablet", use: { ...devices["Galaxy Tab S4 landscape"] }, testMatch: /screens\.spec\.ts/, dependencies: ["desktop"] },
    { name: "flows", use: { ...devices["Desktop Chrome"], viewport: { width: 1440, height: 900 } }, testMatch: /flows\.spec\.ts/, dependencies: ["tablet"] },
  ],
  webServer: [
    {
      command: `dotnet run --project "${apiProject}" --no-launch-profile -- --urls http://localhost:5000`,
      url: "http://localhost:5000/health/ready",
      timeout: 240_000,
      reuseExistingServer: false,
      env: {
        ASPNETCORE_ENVIRONMENT: "Development",
        Mes__Demo__Seed: "true",
        Mes__Database__ConnectionString: `Data Source=${dbPath}`,
        Mes__Auth__SigningKey: "e2e-only-signing-key-not-a-secret-0123456789",
      },
    },
    { command: "npx next start -p 3000", url: "http://localhost:3000/login", timeout: 120_000, reuseExistingServer: false },
  ],
});
