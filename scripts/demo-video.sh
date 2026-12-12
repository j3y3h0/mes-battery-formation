#!/usr/bin/env bash
# A-2: 데모 영상 녹화(개인 프로젝트 / 가상 공장, 시뮬레이션 데이터).
# 결과: docs/screenshots/demo.webm(원본) + docs/screenshots/demo.gif(README 용, 10 MB 이하 확인)
# 필요: .NET 8 SDK, Node 20+, ffmpeg, Playwright Chromium
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/docs/screenshots"
cd "$ROOT/src/web"
npm run build
npx playwright test -c playwright.demo.config.ts --trace off
VIDEO="$(find test-results-demo -name '*.webm' -newer playwright.demo.config.ts | head -n 1)"
[ -n "$VIDEO" ] || { echo "녹화 파일이 없습니다" >&2; exit 1; }
cp "$VIDEO" "$OUT/demo.webm"
# GIF: 960px, 8fps, 장면 전체 팔레트 1개(용량·색 번짐 균형)
ffmpeg -y -loglevel error -i "$OUT/demo.webm" \
  -vf "fps=8,scale=960:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle" \
  "$OUT/demo.gif"
SIZE=$(stat -c %s "$OUT/demo.gif")
echo "demo.gif $((SIZE / 1024)) KB, demo.webm $(( $(stat -c %s "$OUT/demo.webm") / 1024 )) KB"
[ "$SIZE" -le $((10 * 1024 * 1024)) ] || { echo "GIF 가 10 MB 를 넘습니다" >&2; exit 1; }
