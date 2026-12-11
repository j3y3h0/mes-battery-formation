#!/usr/bin/env bash
# 데모 모드(34단계) — 개인 프로젝트 / 가상 공장.
# 가상 PLC(시뮬레이터) → 수집기 → MES API(데모 이력 + 라이브 투입분) → 웹, 한 번에 실행. Ctrl+C 로 모두 종료.
#
#   scripts/demo.sh                       # 시드 34, 배속 x60, 웹 포함
#   scripts/demo.sh --speed 600 --seed 7  # 10분 = 실시간 1초
#   scripts/demo.sh --no-web              # 백엔드만(웹은 따로 npm run dev)
#   scripts/demo.sh --reset               # 데모 DB·수집기 버퍼를 새로 시작
#
# 컨테이너: docker compose up --build (Dockerfile.demo, docker-compose.yml). DEMO_BIND=0.0.0.0 이면 API 를 모든 인터페이스에.
# 포트: API 5000, 웹 3000, 가상 PLC Modbus 5021~5051(docs/PLC_MAP.md). 로그·DB: .demo/
# 비밀 없음: 서명 키는 실행마다 임시로 만들고 파일로 남기지 않는다. 데모 로그인(개인 ID만 입력)은 데모 전용.
set -euo pipefail

SEED=34
SPEED=60
TRAYS=300
WEB=1
RESET=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --seed) SEED="$2"; shift 2 ;;
    --speed) SPEED="$2"; shift 2 ;;
    --trays) TRAYS="$2"; shift 2 ;;
    --no-web) WEB=0; shift ;;
    --reset) RESET=1; shift ;;
    -h|--help) sed -n 2,12p "$0"; exit 0 ;;
    *) echo "알 수 없는 옵션: $1 (--help)" >&2; exit 64 ;;
  esac
done

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEMO="$ROOT/.demo"
[[ -d /opt/dotnet ]] && export PATH="/opt/dotnet:$PATH"
command -v dotnet >/dev/null || { echo "dotnet 8 SDK 가 필요합니다(scripts/dev-env.sh 참고)" >&2; exit 1; }
if [[ $RESET == 1 ]]; then
  # 삭제 대신 이전 데모 폴더를 옆으로 옮겨 보관(.demo.<시각>) — 필요 없으면 직접 지우세요
  [[ -d "$DEMO" ]] && mv "$DEMO" "$DEMO.$(date +%Y%m%d%H%M%S)"
fi
mkdir -p "$DEMO/logs"

PIDS=()
cleanup() {
  echo; echo "종료 중…"
  for p in "${PIDS[@]}"; do kill "$p" 2>/dev/null || true; done
  wait "${PIDS[@]}" 2>/dev/null || true
}
trap 'exit 130' INT TERM   # 신호 → EXIT 트랩에서 한 번만 정리
trap cleanup EXIT

wait_http() { # url, 초
  for _ in $(seq 1 "$2"); do curl -sf "$1" >/dev/null 2>&1 && return 0; sleep 1; done
  echo "시간 초과: $1 (로그: $DEMO/logs)" >&2; return 1
}

echo "▶ 빌드"
dotnet build "$ROOT/Mes.sln" -v q -nologo >"$DEMO/logs/build.log" 2>&1 || { tail -20 "$DEMO/logs/build.log"; exit 1; }

echo "▶ MES API  http://localhost:5000/swagger  (데모 이력 seed=$SEED, 라이브 트레이 $TRAYS개)"
SIGNING_KEY="demo-$(od -An -N24 -tx1 /dev/urandom | tr -d ' \n')"
( cd "$ROOT/src/backend/Mes.Api" && \
  Mes__Database__ConnectionString="Data Source=$DEMO/mes-demo.db" \
  Mes__Demo__Seed=true Mes__Demo__RandomSeed="$SEED" Mes__Demo__LiveTrays="$TRAYS" \
  Mes__Auth__SigningKey="$SIGNING_KEY" Mes__Metrics__AllowAnonymous=true \
  exec dotnet run --no-build --no-launch-profile -- --urls "http://${DEMO_BIND:-localhost}:5000" ) >"$DEMO/logs/api.log" 2>&1 &
PIDS+=($!)
wait_http http://localhost:5000/health/ready 240

TOKEN="$(curl -sf -X POST http://localhost:5000/api/v1/auth/token -H 'content-type: application/json' -d '{"userId":"svc.collector"}' \
  | sed -E 's/.*"accessToken":"([^"]+)".*/\1/')"
[[ -n "$TOKEN" ]] || { echo "수집기 토큰 발급 실패" >&2; exit 1; }

echo "▶ 가상 PLC  Modbus 5021~5051  (seed=$SEED, x$SPEED)"
( cd "$ROOT/src/backend/Mes.Equipment.Simulator" && exec dotnet run --no-build -- --seed "$SEED" --speed "$SPEED" --base-port 5020 ) \
  >"$DEMO/logs/plc.log" 2>&1 &
PIDS+=($!)
sleep 3

echo "▶ 수집기  버퍼 $DEMO/collector-buffer"
( cd "$ROOT/src/backend/Mes.Collector" && MES_BASE_URL=http://localhost:5000/ MES_COLLECTOR_TOKEN="$TOKEN" \
  COLLECTOR_BUFFER_DIR="$DEMO/collector-buffer" exec dotnet run --no-build ) >"$DEMO/logs/collector.log" 2>&1 &
PIDS+=($!)

if [[ $WEB == 1 ]]; then
  command -v npm >/dev/null || { echo "웹은 Node 20+ 필요 — --no-web 으로 백엔드만 실행할 수 있습니다" >&2; exit 1; }
  echo "▶ 웹  http://localhost:3000  (로그인: sv.choi / op.park / qa.lee / admin.it)"
  ( cd "$ROOT/src/web" && { [[ -d node_modules ]] || npm ci --no-audit --no-fund; } && \
    { [[ -f .next/BUILD_ID ]] || npm run build; } && exec npx next start -p 3000 ) >"$DEMO/logs/web.log" 2>&1 &
  PIDS+=($!)
  wait_http http://localhost:3000/login 300
fi

echo
echo "실행 중. 상태: curl -s localhost:5000/metrics | grep -v '^#'   로그: $DEMO/logs   종료: Ctrl+C"
while true; do
  sleep 30 & wait $!   # wait 는 신호에 바로 깨어남 → docker stop(SIGTERM)·Ctrl+C 즉시 정리
  for p in "${PIDS[@]}"; do kill -0 "$p" 2>/dev/null || { echo "프로세스 종료됨(pid $p) — $DEMO/logs 확인" >&2; exit 1; }; done
  printf '%s  ' "$(date +%H:%M:%S)"
  curl -s http://localhost:5000/metrics | grep -E '^mes_collection_events_window|^mes_equipment_stale|^mes_outbox_messages\{status="pending"' | tr '\n' ' '; echo
done
