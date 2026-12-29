#!/usr/bin/env bash
# Compares infra/main.bicep with the real resource group (FULL_CONTEXT §13.3). Only reads: what-if changes nothing.
#
#   scripts/ops/infra-what-if.sh [more `az deployment group what-if` arguments]
#
# Personal values are not in the repository: unless INFRA_* variables are set, they are read from the live resources,
# so the check is about everything else.
set -euo pipefail
cd "$(dirname "$0")/../.."
rg="${RESOURCE_GROUP:-rg-coursesmith-prod}"

admin() { az sql server ad-admin list -g "$rg" -s sql-coursesmith-pv7002 --query "[0].$1" -o tsv; }
export INFRA_SQL_ADMIN_LOGIN="${INFRA_SQL_ADMIN_LOGIN:-$(admin login)}"
export INFRA_SQL_ADMIN_OBJECT_ID="${INFRA_SQL_ADMIN_OBJECT_ID:-$(admin sid)}"
export INFRA_OWNER_IP="${INFRA_OWNER_IP:-$(az sql server firewall-rule show -g "$rg" -s sql-coursesmith-pv7002 -n AllowPavloLaptop --query startIpAddress -o tsv)}"
export INFRA_SSH_PUBLIC_KEY="${INFRA_SSH_PUBLIC_KEY:-$(az vm show -g "$rg" -n vm-bp-agent-01 --query 'osProfile.linuxConfiguration.ssh.publicKeys[0].keyData' -o tsv)}"
export INFRA_ALERT_EMAIL="${INFRA_ALERT_EMAIL:-$(az monitor action-group show -g "$rg" -n ag-breakpoint --query 'emailReceivers[0].emailAddress' -o tsv)}"

# Incremental mode, like a real deployment would be: resources missing in the template are left alone.
az deployment group what-if -g "$rg" --parameters infra/main.bicepparam --mode Incremental \
  --exclude-change-types NoChange Ignore "$@"
