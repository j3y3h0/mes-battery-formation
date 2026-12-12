#!/usr/bin/env bash
# A-4: docs/career/ONE_PAGER.md → docs/career/ONE_PAGER.pdf(A4 1쪽 강제) + 미리보기 PNG.
# 필요: pandoc(마크다운 → HTML), Node + src/web 의 Playwright(npm ci 후). 개인 프로젝트 / 가상 공장.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
OUT="${1:-docs/career}"
TMP="$(mktemp -d)"
pandoc docs/career/ONE_PAGER.md -f gfm -t html5 -s \
  --metadata pagetitle="MES 현대화 1페이지 요약(개인 프로젝트 / 가상 공장)" \
  --css "$ROOT/scripts/one-pager/print.css" -o "$TMP/one-pager.html"
node scripts/one-pager/print.mjs "$TMP/one-pager.html" "$OUT/ONE_PAGER.pdf" "$OUT/ONE_PAGER.png"
echo "임시 파일: $TMP (지우지 않음)"
