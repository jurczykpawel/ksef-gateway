#!/usr/bin/env bash
# Full test suite: unit + integration against a live gateway.
# Used as pre-push hook (via pre-commit) and for manual runs.
#
# Requires: Docker, .env with KSEF_TOKEN + KSEF_NIP + GATEWAY_API_KEY (TEST env).
# Usage: ./scripts/test-full.sh [--all]
# Skip:  SKIP_INTEGRATION=1 git push

set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
COMPOSE_FILE="$REPO_ROOT/docker-compose.yml"
ENV_FILE="$REPO_ROOT/.env"

RED='\033[0;31m'; GREEN='\033[0;32m'; YELLOW='\033[1;33m'; NC='\033[0m'
log()  { echo -e "${NC}[test-full] $*"; }
ok()   { echo -e "${GREEN}[test-full] $*${NC}"; }
warn() { echo -e "${YELLOW}[test-full] $*${NC}"; }
fail() { echo -e "${RED}[test-full] $*${NC}"; }

# Keep the pre-push default unchanged; --all adds every offline Node layer first.
ALL=0
if [ "${1:-}" = "--all" ]; then ALL=1; shift; fi
if [ "$#" -ne 0 ]; then fail "Usage: $0 [--all]"; exit 2; fi
if [ "$ALL" = "1" ]; then
  log "Running PDF, n8n and landing regression layers..."
  (cd "$REPO_ROOT/pdf-service" && npm ci && npx vitest run)
  (cd "$REPO_ROOT/pdf-service" && npx tsc --noEmit --project tsconfig.json)
  (cd "$REPO_ROOT" && node --test "examples/n8n/test/*.test.mjs")
  (cd "$REPO_ROOT/landing" && npm ci && npm run build)
fi

# ── Guards ────────────────────────────────────────────────────────────────────

if [ "${SKIP_INTEGRATION:-0}" = "1" ]; then
  warn "SKIP_INTEGRATION=1 set — skipping integration tests"
  if [ "$ALL" = "1" ]; then fail "Full regression requires integration prerequisites"; exit 1; fi
  exit 0
fi

if [ ! -f "$ENV_FILE" ]; then
  warn ".env not found — skipping integration tests (run: cp .env.example .env)"
  if [ "$ALL" = "1" ]; then fail "Full regression requires integration prerequisites"; exit 1; fi
  exit 0
fi

if ! docker info > /dev/null 2>&1; then
  warn "Docker not running — skipping integration tests"
  if [ "$ALL" = "1" ]; then fail "Full regression requires integration prerequisites"; exit 1; fi
  exit 0
fi

# ── Load credentials ──────────────────────────────────────────────────────────

KSEF_TOKEN=$(grep '^KSEF_TOKEN=' "$ENV_FILE" | cut -d= -f2- || true)
KSEF_NIP=$(grep '^KSEF_NIP=' "$ENV_FILE" | cut -d= -f2- || true)
GATEWAY_API_KEY=$(grep '^GATEWAY_API_KEY=' "$ENV_FILE" | cut -d= -f2- || true)

if [ -z "$KSEF_TOKEN" ] || [ -z "$KSEF_NIP" ]; then
  warn "KSEF_TOKEN or KSEF_NIP missing in .env — skipping integration tests"
  if [ "$ALL" = "1" ]; then fail "Full regression requires integration prerequisites"; exit 1; fi
  exit 0
fi

if [ -z "$GATEWAY_API_KEY" ]; then
  warn "GATEWAY_API_KEY missing in .env — skipping integration tests (run: openssl rand -hex 32)"
  if [ "$ALL" = "1" ]; then fail "Full regression requires integration prerequisites"; exit 1; fi
  exit 0
fi

# ── Gateway lifecycle ─────────────────────────────────────────────────────────

GATEWAY_URL="http://localhost:8080"
STARTED_GATEWAY=0

gateway_running() {
  curl -sf "$GATEWAY_URL/health" > /dev/null 2>&1
}

if gateway_running; then
  log "Gateway already running at $GATEWAY_URL"
else
  log "Starting gateway..."
  docker compose -f "$COMPOSE_FILE" --env-file "$ENV_FILE" up -d --build --quiet-pull > /dev/null 2>&1
  STARTED_GATEWAY=1

  log "Waiting for gateway to be healthy..."
  for i in $(seq 1 30); do
    if gateway_running; then break; fi
    sleep 2
  done

  if ! gateway_running; then
    fail "Gateway failed to start. Check: docker compose logs"
    docker compose -f "$COMPOSE_FILE" down > /dev/null 2>&1
    exit 1
  fi
fi

ok "Gateway ready at $GATEWAY_URL"

# ── Cleanup on exit ───────────────────────────────────────────────────────────

cleanup() {
  if [ "$STARTED_GATEWAY" = "1" ]; then
    log "Stopping gateway..."
    docker compose -f "$COMPOSE_FILE" down > /dev/null 2>&1
  fi
}
trap cleanup EXIT

# ── Run tests ─────────────────────────────────────────────────────────────────

# Clean stale build artifacts to avoid cross-container cache conflicts
find "$REPO_ROOT/src" -name "obj" -type d -exec rm -rf {} + 2>/dev/null || true

log "Running full test suite (unit + integration)..."

# Live KSeF TEST sends tagged Cadence=Nightly share a small hourly session quota: skipped unless INCLUDE_NIGHTLY=1.
NIGHTLY_FILTER="--filter Cadence!=Nightly"
if [ "${INCLUDE_NIGHTLY:-0}" = "1" ]; then NIGHTLY_FILTER=""; fi

# The API is published on loopback: Linux reaches it through the host network,
# Docker Desktop through host.docker.internal.
if [ "$(uname)" = "Linux" ]; then
  NETWORK_ARG="--network=host"; TEST_GATEWAY_URL="$GATEWAY_URL"
else
  NETWORK_ARG="--add-host=host.docker.internal:host-gateway"; TEST_GATEWAY_URL="http://host.docker.internal:8080"
fi

docker run --rm \
  "$NETWORK_ARG" \
  -e KSEF_NIP="$KSEF_NIP" \
  -e GATEWAY_API_KEY="$GATEWAY_API_KEY" \
  -e GATEWAY_URL="$TEST_GATEWAY_URL" \
  -v "$REPO_ROOT:/repo" \
  -v "$REPO_ROOT/vendor:/vendor:ro" \
  -v "$REPO_ROOT/src:/src" \
  -v "$REPO_ROOT/tools:/src/tools:ro" \
  -v "$REPO_ROOT/CONTRIBUTING.md:/docs/CONTRIBUTING.md:ro" \
  -v "$REPO_ROOT/README.md:/docs/README.md:ro" \
  -v "$REPO_ROOT/README.en.md:/docs/README.en.md:ro" \
  -v "$REPO_ROOT/examples:/docs/examples:ro" \
  -v "$REPO_ROOT/docs:/docs/docs:ro" \
  mcr.microsoft.com/dotnet/sdk:11.0 \
  bash -c "
    set -euo pipefail
    cd /src
    dotnet restore KSeFGateway.Api.Tests/KSeFGateway.Api.Tests.csproj --configfile nuget.config -q
    dotnet test KSeFGateway.Api.Tests/KSeFGateway.Api.Tests.csproj -c Release --no-restore --verbosity normal $NIGHTLY_FILTER
  "

ok "All tests passed ✓"
