#!/usr/bin/env bash
# 개발 환경 준비(리눅스 컨테이너 기준). source scripts/dev-env.sh
# - .NET 8 SDK 가 없으면 /opt/dotnet 에 설치
# - MSSQL 컨테이너를 랜덤 SA 비밀번호로 띄우고 MES_MSSQL_CONNECTION 을 export
set -euo pipefail
if ! command -v dotnet >/dev/null 2>&1 && [ ! -x /opt/dotnet/dotnet ]; then
  curl -sSL -o /tmp/dotnet-install.sh https://dot.net/v1/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 8.0 --install-dir /opt/dotnet
fi
export PATH=/opt/dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [ "${WITH_MSSQL:-0}" = "1" ] && command -v docker >/dev/null 2>&1; then
  if ! docker ps --format '{{.Names}}' | grep -q '^mes-mssql$'; then
    PW="Dev_$(openssl rand -hex 8)_Aa1"
    docker run -d --name mes-mssql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="$PW" -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest >/dev/null
    echo "$PW" > "${TMPDIR:-/tmp}/mes-mssql.pw"
    sleep 20
  fi
  PW=$(cat "${TMPDIR:-/tmp}/mes-mssql.pw")
  export MES_MSSQL_CONNECTION="Server=localhost,1433;User Id=sa;Password=$PW;TrustServerCertificate=True;Database=mes_test"
fi
