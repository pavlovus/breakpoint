#!/usr/bin/env bash
# Breakpoint performance gate (FR-10 AC3): starts a run of a scenario through the CI API, waits for its verdict
# and turns it into an exit code a pipeline understands.
#
#   BREAKPOINT_URL=https://app-breakpoint-pv7002.azurewebsites.net BREAKPOINT_CI_TOKEN=bp_... \
#     scripts/perf-gate.sh <scenarioId> [label]
#
# With PERF_GATE_MAX_P95_REGRESSION=<percent> the gate also fails when p95 is more than that much above the scenario's
# baseline run (FR-09 AC3). Without a baseline there is nothing to compare, and only the thresholds count.
#
# Exit codes: 0 = Passed; 1 = Failed (thresholds breached or slower than the baseline allows); 2 = Inconclusive or error (run cancelled, failed or
# timed out, start refused, token refused, API unreachable).
# When it gives up waiting (planned duration + PERF_GATE_EXTRA_SECONDS) or the pipeline cancels the step
# (SIGINT/SIGTERM), it cancels its run first: load never goes on without someone watching it.
# Needs bash (3.2+), curl, jq. Optional: PERF_GATE_POLL_SECONDS (default 5), PERF_GATE_EXTRA_SECONDS (default 180).
set -euo pipefail

readonly POLL_SECONDS="${PERF_GATE_POLL_SECONDS:-5}"
readonly EXTRA_SECONDS="${PERF_GATE_EXTRA_SECONDS:-180}"

log() { printf 'perf-gate: %s\n' "$*"; }
error() {
  # Azure Pipelines lists these on the run's summary page.
  if [[ -n "${TF_BUILD:-}" ]]; then printf '##vso[task.logissue type=error]%s\n' "$*"; fi
  printf 'perf-gate: %s\n' "$*" >&2
}
fail() { error "$*"; exit 2; }

[[ $# -ge 1 && $# -le 2 ]] || fail "usage: BREAKPOINT_URL=... BREAKPOINT_CI_TOKEN=... perf-gate.sh <scenarioId> [label]"
[[ -n "${BREAKPOINT_URL:-}" ]] || fail "BREAKPOINT_URL is not set"
token="${BREAKPOINT_CI_TOKEN:-}"
# An Azure DevOps variable that doesn't exist reaches the script as the literal text "$(Name)".
[[ -n "$token" && "$token" != '$('* ]] || fail "BREAKPOINT_CI_TOKEN is not set (map the secret pipeline variable into the step's env)"
# The token goes into a curl config line below: only the characters a real token has, so nothing can be injected.
[[ "$token" =~ ^[A-Za-z0-9_-]+$ ]] || fail "BREAKPOINT_CI_TOKEN does not look like a CI token (bp_...)"
MAX_REGRESSION="${PERF_GATE_MAX_P95_REGRESSION:-}"
# As above: an undefined pipeline variable means "not wanted" here, because this check is optional.
[[ "$MAX_REGRESSION" != '$('* ]] || MAX_REGRESSION=""
[[ -z "$MAX_REGRESSION" || "$MAX_REGRESSION" =~ ^[0-9]{1,3}(\.[0-9]+)?$ ]] ||
  fail "PERF_GATE_MAX_P95_REGRESSION must be a percentage like 15 or 7.5, got '$MAX_REGRESSION'"
readonly MAX_REGRESSION
command -v curl >/dev/null || fail "curl is required"
command -v jq >/dev/null || fail "jq is required"

readonly SCENARIO_ID="$1" LABEL="${2:-}" BASE="${BREAKPOINT_URL%/}"
[[ "$SCENARIO_ID" =~ ^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$ ]] ||
  fail "the scenario id must be a GUID, got '$SCENARIO_ID' (in a pipeline: is the variable set?)"
BODY_FILE="$(mktemp)"
readonly BODY_FILE
trap 'rm -f "$BODY_FILE"' EXIT
RUN_ID=""
STATUS=""
BODY=""

# call <method> <path> [json]: sets STATUS (HTTP status, 000 = no answer) and BODY. The token reaches curl as a config
# line on stdin, so it never appears in the process list or in the log.
call() {
  local method="$1" path="$2" data="${3:-}"
  local args
  args=(--silent --show-error --output "$BODY_FILE" --write-out '%{http_code}' --request "$method"
    --connect-timeout 10 --max-time 30 --header 'Accept: application/json' --config -)
  if [[ -n "$data" ]]; then
    args+=(--header 'Content-Type: application/json' --data "$data")
  fi
  : >"$BODY_FILE"
  STATUS="$(printf 'header = "Authorization: Bearer %s"\n' "$token" | curl "${args[@]}" "$BASE$path")" || STATUS="000"
  BODY="$(cat "$BODY_FILE")"
}

# The ProblemDetails of an error answer in one line (title, detail, validation errors), or the raw body.
problem() {
  jq -r '[.title, .detail, ((.errors // {}) | to_entries[] | "\(.key): \(.value | join(", "))")]
    | map(select(. != null)) | join(" - ")' <<<"$BODY" 2>/dev/null || printf '%s' "$BODY"
}

cancel_run() {
  [[ -n "$RUN_ID" ]] || return 0
  log "cancelling run $RUN_ID"
  call POST "/api/ci/runs/$RUN_ID/cancel"
  case "$STATUS" in
    202) log "run $RUN_ID cancelled" ;;
    409) ;; # it ended meanwhile
    *) error "could not cancel run $RUN_ID (HTTP $STATUS); the platform's watchdog ends it at its planned duration + 2 min" ;;
  esac
}

on_signal() {
  trap - INT TERM
  error "interrupted"
  cancel_run
  exit 2
}
trap on_signal INT TERM

# --- start
payload="$(jq -cn --arg s "$SCENARIO_ID" --arg l "$LABEL" '{scenarioId: $s} + (if $l == "" then {} else {label: $l} end)')"
log "starting scenario $SCENARIO_ID${LABEL:+ (label $LABEL)} on $BASE"
call POST /api/ci/runs "$payload"
case "$STATUS" in
  202) ;;
  000) fail "no answer from $BASE" ;;
  401) fail "the CI token was refused (HTTP 401): revoked, mistyped or for another platform" ;;
  *) fail "the run was not started (HTTP $STATUS): $(problem)" ;;
esac
RUN_ID="$(jq -r '.runId // empty' <<<"$BODY")"
[[ "$RUN_ID" =~ ^[0-9a-fA-F-]{36}$ ]] || { RUN_ID=""; fail "unexpected answer to the start: $BODY"; }
planned="$(jq -r '.plannedDurationSeconds' <<<"$BODY")"
log "run $RUN_ID queued: ${planned}s planned; report: $(jq -r '.reportUrl' <<<"$BODY")"

# --- wait for the verdict
deadline=$(($(date +%s) + planned + EXTRA_SECONDS))
# The start answer's status (Queued): known even if the deadline comes before the first poll.
last="$(jq -r '.status // empty' <<<"$BODY")"
while :; do
  if (($(date +%s) >= deadline)); then
    error "no verdict ${EXTRA_SECONDS}s after the planned end (status: ${last:-unknown})"
    if [[ "$last" == Queued ]]; then error "no load agent took the run: is the agent online (Admin > Agents)?"; fi
    cancel_run
    exit 2
  fi
  # In the background + wait: a signal is handled at once instead of after the sleep.
  sleep "$POLL_SECONDS" &
  wait $!
  call GET "/api/ci/runs/$RUN_ID${MAX_REGRESSION:+?maxP95RegressionPercent=$MAX_REGRESSION}"
  case "$STATUS" in
    200) ;;
    000 | 429 | 5??)
      # A restart of the control plane or a resuming database: keep waiting until the deadline.
      log "poll answered HTTP $STATUS; retrying"
      continue
      ;;
    *)
      error "polling failed (HTTP $STATUS): $(problem)"
      cancel_run
      exit 2
      ;;
  esac
  status="$(jq -r '.status' <<<"$BODY")"
  if [[ "$status" != "$last" ]]; then
    log "status: $status"
    last="$status"
  fi
  case "$status" in Completed | Failed | Cancelled | TimedOut) break ;; esac
done
RUN_ID="" # ended: nothing left to cancel

# --- report and verdict
jq -r '
  "Status:   \(.status)\(if .failureReason then " (\(.failureReason))" else "" end)",
  "Verdict:  \(.verdict // "none")",
  (if .error then "Error:    \(.error)" else empty end),
  (.summary // empty
    | "Summary:  \(.sentence)",
      "Requests: \(.requests) (\(.averageRequestsPerSecond) req/s on average, peak \(.peakVirtualUsers) virtual users), \(.errorRatePercent) % errors",
      "Latency:  p95 \(.p95Ms) ms, p99 \(.p99Ms) ms",
      (.checks[] | "Check:    \(if .passed then "PASS" else "FAIL" end) \(if .stepName then "[\(.stepName)] " else "" end)\(.metric) = \(if .noData then "no requests" else .measured end) (limit \(.limit))")),
  (.baseline // empty
    | if .runId == null then "Baseline: none marked for this scenario; nothing to compare with"
      else "Baseline: \(if .passed then "PASS" else "FAIL" end) p95 was \(.p95Ms) ms\(if .changePercent == null then "" else ", change \(.changePercent) %" end) (limit +\(.maxRegressionPercent) %)",
        (if .scenarioChanged then "Note:     the scenario was edited after its baseline run; mark a new baseline to compare like with like" else empty end)
      end),
  "Report:   \(.reportUrl)"' <<<"$BODY"

case "$(jq -r '.verdict // empty' <<<"$BODY")" in
  Passed)
    if [[ -n "$MAX_REGRESSION" ]]; then
      case "$(jq -r '.baseline.passed' <<<"$BODY")" in
        true) ;;
        false)
          error "performance gate FAILED: p95 is more than $MAX_REGRESSION % above the baseline"
          exit 1
          ;;
        *) fail "the platform did not compare the run with its baseline" ;;
      esac
    fi
    log "PASSED"
    exit 0
    ;;
  Failed)
    error "performance gate FAILED: thresholds breached (see the checks above)"
    exit 1
    ;;
  *)
    error "performance gate INCONCLUSIVE: the run ended $status without a pass/fail verdict"
    exit 2
    ;;
esac
