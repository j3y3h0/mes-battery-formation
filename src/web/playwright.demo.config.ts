import { defineConfig, devices } from "@playwright/test";
import os from "os";
import path from "path";

// A-2 데모 녹화 전용(CI 테스트 아님). 실행: scripts/demo-video.sh
// e2e 와 같은 구성(데모 이력 시드 + 임시 SQLite + Next 프로덕션 빌드). 실시간 장면은 녹화 스크립트가
// 설비 이벤트를 직접 넣어서 만든다 → 가상 PLC 난수·타이밍과 무관하게 매번 같은 영상.
const dbPath = path.join(os.tmpdir(), `mes-demo-video-${process.pid}.db`);
const apiProject = path.resolve(__dirname, "../backend/Mes.Api");

export default defineConfig({
  testDir: "./demo",
  outputDir: "./test-results-demo",
  workers: 1,
  timeout: 180_000,
  reporter: "list",
  use: {
    ...devices["Desktop Chrome"],
    baseURL: "http://localhost:3000",
    viewport: { width: 1280, height: 720 },
    deviceScaleFactor: 1,
    locale: "ko-KR",
    timezoneId: "Asia/Seoul",
    trace: "off",
    video: { mode: "on", size: { width: 1280, height: 720 } },
  },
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
        Mes__Auth__SigningKey: "demo-video-only-signing-key-not-a-secret-0123",
      },
    },
    { command: "npx next start -p 3000", url: "http://localhost:3000/login", timeout: 120_000, reuseExistingServer: false },
  ],
});
