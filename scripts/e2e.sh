#!/usr/bin/env bash
# End-to-end test (FULL_CONTEXT §18): the real API with the built SPA, a real agent and a real Slowshop on this machine,
# driven through the browser. Everything it starts, it stops: a throwaway SQL Server container, the API; the test itself
# starts Slowshop and the agent. Needs Docker, `dotnet build`, `npm ci`, `npm run build` and the Playwright browser
# (`npx playwright install --only-shell chromium` in web).
#
# Usage: scripts/e2e.sh [playwright arguments]      CONFIGURATION=Release for a Release build.
set -euo pipefail
cd "$(dirname "$0")/.."

configuration=${CONFIGURATION:-Debug}
export E2E_API_PORT=${E2E_API_PORT:-5111} E2E_SLOWSHOP_PORT=${E2E_SLOWSHOP_PORT:-5211}
export E2E_LOGS=${E2E_LOGS:-$PWD/web/test-results/logs}
export E2E_CONFIGURATION=$configuration
[[ -f src/Breakpoint.Api/wwwroot/index.html ]] || { echo "No SPA in wwwroot: run 'npm run build' in web first." >&2; exit 1; }

# Fresh every time and never stored.
password="E2e-$(openssl rand -hex 16)"
export E2E_PASSWORD=$password
mkdir -p "$E2E_LOGS"

api_pid='' container=''
cleanup() {
  [[ -z $api_pid ]] || { kill "$api_pid" 2>/dev/null; wait "$api_pid" 2>/dev/null; } || true
  [[ -z $container ]] || docker stop --time 1 "$container" >/dev/null || true
}
trap cleanup EXIT

echo "Starting SQL Server..."
# The password goes through the environment, so it is not in the process list.
container=$(ACCEPT_EULA=Y MSSQL_SA_PASSWORD=$password docker run --detach --rm --platform linux/amd64 \
  --env ACCEPT_EULA --env MSSQL_SA_PASSWORD --publish 127.0.0.1::1433 mcr.microsoft.com/mssql/server:2022-latest)
sql_port=$(docker port "$container" 1433/tcp | head -1 | sed 's/.*://')
connection() { echo "Server=127.0.0.1,$sql_port;Database=$1;User Id=sa;Password=$password;TrustServerCertificate=True"; }
export E2E_SLOWSHOP_DB; E2E_SLOWSHOP_DB=$(connection slowshop)

for _ in $(seq 90); do
  docker logs "$container" 2>&1 | grep -q 'Recovery is complete' && break
  sleep 1
done

echo "Creating the databases..."
migrate() { dotnet ef database update --project "src/$1" --configuration "$configuration" --no-build --connection "$2" >"$E2E_LOGS/$1-migrations.log" 2>&1 || { cat "$E2E_LOGS/$1-migrations.log" >&2; exit 1; }; }
migrate Breakpoint.Api "$(connection breakpoint)"
migrate Slowshop.Api "$E2E_SLOWSHOP_DB"

echo "Starting the API on port $E2E_API_PORT..."
# Development, for its loopback targets and seeded accounts; the empty value keeps telemetry off whatever user-secrets say.
(
  cd src/Breakpoint.Api
  exec env ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS="http://localhost:$E2E_API_PORT" \
    ConnectionStrings__Default="$(connection breakpoint)" DevSeed__Password="$password" Bootstrap__AdminEmail= \
    Targets__AllowedPorts__0="$E2E_SLOWSHOP_PORT" APPLICATIONINSIGHTS_CONNECTION_STRING= \
    dotnet "bin/$configuration/net10.0/Breakpoint.Api.dll"
) >"$E2E_LOGS/api.log" 2>&1 &
api_pid=$!
for _ in $(seq 60); do
  curl --silent --fail --output /dev/null "http://localhost:$E2E_API_PORT/health/ready" && ready=1 && break
  kill -0 "$api_pid" 2>/dev/null || break
  sleep 1
done
[[ ${ready:-} ]] || { tail -30 "$E2E_LOGS/api.log" >&2; exit 1; }

cd web
npx playwright test "$@"
