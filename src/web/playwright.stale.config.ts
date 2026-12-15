import { defineConfig } from "@playwright/test";
import memory from "./playwright.memory.config";

// 통신 지연 시드로 실행 중인 메모리 데모를 사용한다.
export default defineConfig(memory, { testMatch: "**/demo-stale.spec.ts" });
