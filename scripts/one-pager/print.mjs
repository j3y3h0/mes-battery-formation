// HTML → A4 PDF(Playwright Chromium). 1쪽이 아니면 실패한다. 사용: node print.mjs <in.html> <out.pdf> <preview.png>
import { createRequire } from "module";
import { readFileSync } from "fs";
import path from "path";

const require = createRequire(path.resolve(process.cwd(), "src/web/package.json")); // 웹 프로젝트의 Playwright 를 쓴다
const { chromium } = require("@playwright/test");
const [html, pdf, png] = process.argv.slice(2);

const browser = await chromium.launch();
const page = await browser.newPage();
await page.goto("file://" + path.resolve(html));
await page.pdf({ path: pdf, format: "A4", printBackground: true, preferCSSPageSize: true });
// 미리보기(캡처로 잘림 확인): A4 96dpi 폭 794px, 인쇄 미디어로
await page.emulateMedia({ media: "print" });
await page.setViewportSize({ width: 794, height: 1123 });
await page.screenshot({ path: png, fullPage: true });
await browser.close();

const pages = (readFileSync(pdf, "latin1").match(/\/Type\s*\/Page(?!s)/g) ?? []).length;
console.log(`${pdf}: ${pages}쪽`);
if (pages !== 1) {
  console.error("1쪽이 아닙니다 — ONE_PAGER.md 를 줄이세요");
  process.exit(1);
}
