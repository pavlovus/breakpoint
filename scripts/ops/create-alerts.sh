#!/usr/bin/env bash
# Creates the Phase A alerts of FULL_CONTEXT §16.3 (ADR-042) with the Azure CLI.
#
#   ALERT_EMAIL=<address> scripts/ops/create-alerts.sh
#
# Idempotent: anything that already exists is left as it is (to change a rule, delete it in the portal and run
# this again). The address comes from the environment only, so it is never committed.
# Optional overrides: RESOURCE_GROUP, API_APP, PLATFORM_APP_INSIGHTS.
set -euo pipefail

: "${ALERT_EMAIL:?Set ALERT_EMAIL to the address that should get the alerts (it is not stored in the repo).}"
rg="${RESOURCE_GROUP:-rg-coursesmith-prod}"
api_app="${API_APP:-app-breakpoint-pv7002}"
appi="${PLATFORM_APP_INSIGHTS:-appi-coursesmith-prod}"
action_group="ag-breakpoint"
kql_dir="$(cd "$(dirname "$0")/../../docs/kql" && pwd)"

# Some `az monitor` groups ship as extensions on older CLIs: install them without a prompt.
export AZURE_EXTENSION_USE_DYNAMIC_INSTALL=yes_without_prompt

exists() { "$@" --only-show-errors >/dev/null 2>&1; }

# The alert query is the .kql file without its comments; it must be a single block.
alert_query() {
  local query
  query="$(grep -v '^[[:space:]]*//' "$kql_dir/$1" | sed '/^[[:space:]]*$/d')"
  if [[ -z "$query" ]]; then
    echo "error: $1 has no query" >&2
    exit 1
  fi
  printf '%s' "$query"
}

rg_id="$(az group show -n "$rg" --query id -o tsv)"
app_id="$(az webapp show -g "$rg" -n "$api_app" --query id -o tsv)"
appi_id="$(az resource show -g "$rg" -n "$appi" --resource-type microsoft.insights/components --query id -o tsv)"

if exists az monitor action-group show -g "$rg" -n "$action_group"; then
  echo "= action group $action_group exists"
else
  az monitor action-group create -g "$rg" -n "$action_group" --short-name bp-alerts \
    --action email owner "$ALERT_EMAIL" --only-show-errors -o none
  echo "+ action group $action_group (email)"
fi
ag_id="$(az monitor action-group show -g "$rg" -n "$action_group" --query id -o tsv)"

# 1. Agent offline (MUST): edge-triggered, see docs/kql/agent-offline.kql.
if exists az monitor scheduled-query show -g "$rg" -n alert-agent-offline; then
  echo "= alert-agent-offline exists"
else
  az monitor scheduled-query create -g "$rg" -n alert-agent-offline --scopes "$appi_id" \
    --condition "count 'Offline' > 0" --condition-query Offline="$(alert_query agent-offline.kql)" \
    --evaluation-frequency 5m --window-size 15m --severity 2 --auto-mitigate true --action-groups "$ag_id" \
    --description "The load agent stopped sending heartbeats (none in the last 5 min). Runbook: docs/runbooks/incident.md#agent-offline" \
    --only-show-errors -o none
  echo "+ alert-agent-offline"
fi

# The VM shuts itself down at 23:00 UTC: that silence is planned, so it sends no email.
if exists az monitor alert-processing-rule show -g "$rg" -n apr-agent-nightly-shutdown; then
  echo "= apr-agent-nightly-shutdown exists"
else
  az monitor alert-processing-rule create -g "$rg" -n apr-agent-nightly-shutdown \
    --rule-type RemoveAllActionGroups --scopes "$rg_id" --filter-alert-rule-name Equals alert-agent-offline \
    --schedule-recurrence-type Daily --schedule-recurrence-start-time 22:55:00 --schedule-recurrence-end-time 23:20:00 \
    --schedule-time-zone UTC --description "Planned: auto-shutdown of vm-bp-agent-01 at 23:00 UTC" \
    --only-show-errors -o none
  echo "+ apr-agent-nightly-shutdown (22:55-23:20 UTC daily)"
fi

# 2. Control plane HTTP 5xx > 5 in 5 min (MUST): a platform metric, free and exact.
if exists az monitor metrics alert show -g "$rg" -n alert-api-5xx; then
  echo "= alert-api-5xx exists"
else
  az monitor metrics alert create -g "$rg" -n alert-api-5xx --scopes "$app_id" \
    --condition "total Http5xx > 5" --window-size 5m --evaluation-frequency 1m --severity 2 --action "$ag_id" \
    --description "More than 5 server errors in 5 min on the control plane. Runbook: docs/runbooks/incident.md#control-plane-5xx" \
    --only-show-errors -o none
  echo "+ alert-api-5xx"
fi

# 3. A run lost its agent (SHOULD): see docs/kql/agent-lost.kql.
if exists az monitor scheduled-query show -g "$rg" -n alert-agent-lost; then
  echo "= alert-agent-lost exists"
else
  az monitor scheduled-query create -g "$rg" -n alert-agent-lost --scopes "$appi_id" \
    --condition "count 'Lost' > 0" --condition-query Lost="$(alert_query agent-lost.kql)" \
    --evaluation-frequency 15m --window-size 15m --severity 3 --auto-mitigate true --action-groups "$ag_id" \
    --description "A run failed because its agent died or restarted. Runbook: docs/runbooks/incident.md#run-lost-its-agent" \
    --only-show-errors -o none
  echo "+ alert-agent-lost"
fi

echo "Done. Test the email: Azure portal → Monitor → Action groups → $action_group → Test."
