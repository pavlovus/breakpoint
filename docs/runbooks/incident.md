# Runbook: incidents

What to do when an alert fires or something looks wrong in production. Each section: **symptoms → where to look → fix → rollback**. Design background: `FULL_CONTEXT.md` §16 (observability) and §14 (the agent VM). The queries are in `docs/kql/`; the alerts come from `scripts/ops/create-alerts.sh` (§16.3).

Names used below: resource group `rg-coursesmith-prod`, control plane `app-breakpoint-pv7002`, target `app-slowshop-pv7002`, VM `vm-bp-agent-01` (`azureuser@57.174.224.32`), App Insights `appi-coursesmith-prod` (platform) and `appi-slowshop-prod` (target), SQL server `sql-coursesmith-pv7002`.

## First five minutes

1. **Stop the load if in doubt.** A load test that misbehaves is the one thing here that can hurt someone else's system: [kill switch](#stop-all-load-now-kill-switch) first, diagnose after.
2. `curl -s https://app-breakpoint-pv7002.azurewebsites.net/health/ready` → `Healthy` means the app and its database answer.
3. Open `appi-coursesmith-prod` → Logs and run `failed-requests.kql` and `agent-heartbeat.kql` for the last hour.
4. Write down the time you noticed it and what you changed last (a push, an app setting, a VM change). You'll need it for the postmortem.

## Stop all load now (kill switch)

Cancels every active run at once and refuses new ones (FR-12 AC4). As the admin, in the browser console on the control plane (the `XSRF-TOKEN` cookie is readable on purpose, see `vm-setup.md` §2):

```js
const xsrf = document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN=')).split('=')[1];
await fetch('/api/admin/kill-switch', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  body: JSON.stringify({ enabled: true }),
});
```

The agent learns about it in the answer to its next metrics post (≤ 2 s) and stops. If the control plane itself is down, stop the agent instead: `ssh azureuser@57.174.224.32 sudo systemctl stop breakpoint-agent`, or deallocate the VM (`az vm deallocate -g rg-coursesmith-prod -n vm-bp-agent-01`). Turn the switch off again with `{ enabled: false }`; the audit log records both.

## Agent offline

**Alert:** `alert-agent-offline`, "The load agent stopped sending heartbeats". The rule fires once, when heartbeats stop; the nightly shutdown at 23:00 UTC is muted.

**Symptoms:** runs stay `Queued`; the agent shows offline in the admin agents list; `agent-heartbeat.kql` drops to 0 per minute.

**Where to look:**

```bash
az vm get-instance-view -g rg-coursesmith-prod -n vm-bp-agent-01 \
  --query "instanceView.statuses[?starts_with(code,'PowerState/')].displayStatus" -o tsv   # VM running / deallocated?
ssh azureuser@57.174.224.32
systemctl status breakpoint-agent breakpoint-agent-guard
journalctl -u breakpoint-agent -n 100 --no-pager
```

| What you see | Cause | Fix |
|---|---|---|
| VM deallocated | auto-shutdown at 23:00 UTC, or someone stopped it | `az vm start -g rg-coursesmith-prod -n vm-bp-agent-01`; the agent starts with the VM |
| `az vm start` fails with `AllocationFailed` | the region has no capacity for this VM size | try again later, or move to another series: `az vm resize -g rg-coursesmith-prod -n vm-bp-agent-01 --size <size>`, which also starts it (ADR-048) |
| SSH times out | your public IP changed (NSG rule `AllowSSHFromPavlo`) | update the NSG rule and ufw (`vm-setup.md` §1) |
| `401` in the log | agent secret rotated, or the agent was disabled | admin agents list; rotate and paste the new `agent.env` (`vm-setup.md` §2) |
| restarts every 5 s, "Invalid agent configuration" | `agent.env` empty or wrong | `sudoedit /etc/breakpoint-agent/agent.env` |
| `breakpoint-agent-guard` failed | nftables rule didn't load; the agent `Requires=` it, so it won't start | `journalctl -u breakpoint-agent-guard`; `sudo bash ~/breakpoint/deploy/vm/bootstrap.sh` re-applies it |
| started failing right after a deploy | the new release is broken | rollback, below |
| control plane unreachable in the log | the control plane is down | [Control plane 5xx](#control-plane-5xx) |

**Rollback:** `sudo /opt/breakpoint-agent/bin/rollback.sh` swaps `current` and `previous` and restarts the agent. Running it again rolls forward. Then find out why the release failed before the next pipeline run deploys it again.

## Run lost its agent

**Alert:** `alert-agent-lost`. A run ended `Failed` / `AgentLost`, either because there were no metrics for 15 s (watchdog) or because the agent asked for new work while it still held a running run (it restarted mid-run).

**Where to look:** `agent-lost.kql` gives the run and agent ids. Then, on the VM, look at the minutes around that time:

```bash
journalctl -u breakpoint-agent --since "<time - 5 min>" --until "<time + 2 min>" --no-pager
dmesg -T | grep -iE 'killed process|out of memory'      # OOM kill at cap load (1 GB RAM)
systemctl show breakpoint-agent -p NRestarts             # did systemd restart it?
```

**Fix:** an OOM kill means the run was too big for the VM: `free -h`, check the swap is on, consider a larger size (ADR-028). A crash with a stack trace in the journal is a bug: open an issue with the trace, then roll back. A one-off restart during a deploy should not happen (`deploy.sh` waits for an active run): check `/run/breakpoint-agent/state` handling. The lost run itself needs nothing: it already ended, and its report covers the seconds that did run.

## Run stuck

A run in a non-final state for too long. The watchdog ends every stuck state on its own, so "stuck" usually means "waiting for the watchdog" or "the watchdog isn't running".

| State | Normally lasts | Watchdog ends it after | Usual cause |
|---|---|---|---|
| `Queued` | ≤ 20 s (the agent's long poll) | 30 min → `TimedOut`, "No agent picked the run up in time." | no agent online: [Agent offline](#agent-offline) |
| `Assigned` | ~1 s | 30 s → back to `Queued` once, then `Failed` / `AgentDidNotStart` | the agent took it and crashed before starting |
| `Running` | the planned duration | no metrics for 15 s → `Failed` / `AgentLost`; planned + 120 s → `TimedOut` | [Run lost its agent](#run-lost-its-agent) |

**Fix:** cancel it from the run page (Stop run), or for every run at once use the [kill switch](#stop-all-load-now-kill-switch). If nothing changes a run's state, the watchdog may have stopped: look for `Watchdog sweep failed` in `traces` (it logs the exception), then restart the app (`az webapp restart -g rg-coursesmith-prod -n app-breakpoint-pv7002`). The watchdog resumes from the database on start.

## "Too many open files" or "Cannot assign requested address"

**Symptoms:** at higher load, the run's error table fills with connection errors; the agent journal shows `Too many open files` (EMFILE) or `Cannot assign requested address` (EADDRNOTAVAIL).

**Where to look:**

```bash
cat /proc/$(pidof dotnet)/limits | grep 'open files'      # must be 65535
systemctl show breakpoint-agent -p LimitNOFILE
ls /proc/$(pidof dotnet)/fd | wc -l                       # sockets in use now
ss -s                                                     # established vs TIME_WAIT
sysctl net.ipv4.ip_local_port_range net.ipv4.tcp_tw_reuse
```

**Fix:**

- **EMFILE:** the unit's `LimitNOFILE=65535` isn't applied (`/etc/security/limits.conf` does not apply to systemd services). Restore the unit from `deploy/vm/breakpoint-agent.service`, then `sudo systemctl daemon-reload && sudo systemctl restart breakpoint-agent`.
- **EADDRNOTAVAIL:** ephemeral ports ran out. Re-apply `99-breakpoint-sysctl.conf` (`sudo sysctl --system`). If the target closes every connection (no keep-alive), each request burns a port for 60 s in `TIME_WAIT`: lower the run's rate.

**Rollback:** `bootstrap.sh` is idempotent: re-running it restores every file it manages.

## Control plane 5xx

**Alert:** `alert-api-5xx`, "More than 5 server errors in 5 min on the control plane".

**Where to look:**

1. `failed-requests.kql`: which endpoint, which status, which exception. Then `trace-by-id.kql` with an `operation_Id` shows the request with its SQL calls and logs.
2. `/health/ready`: if it isn't `Healthy`, the database is the problem: [SQL paused or slow to resume](#sql-paused-or-slow-to-resume).
3. Live log stream: `az webapp log tail -g rg-coursesmith-prod -n app-breakpoint-pv7002` (enable it first with `az webapp log config -g rg-coursesmith-prod -n app-breakpoint-pv7002 --application-logging filesystem --level warning`).
4. Did it start with a deployment? Azure DevOps → Pipelines → the last run's time vs the first 5xx.

**Fix:** a crash loop after a release → roll back. A burst of `SqlException` timeouts → SQL resuming, usually gone in a minute. Antiforgery 400s are not 5xx and not an incident.

**Rollback:** B1 has no deployment slots. Re-run the **Deploy** stage of the last good pipeline run (Azure DevOps → that run → Deploy → *Rerun stage*): it redeploys that run's `api.zip`. Migrations only move forward. All of them so far are additive (no dropped, renamed or altered columns), so the older code runs on the newer schema. Keep it that way, and never roll a database back by hand. If a migration itself is wrong, fix it with a new migration.

## SQL paused or slow to resume

The databases are serverless with the free offer (§13.6): they auto-pause after an hour without connections. The first request after that waits while the database resumes, which takes up to about a minute.

**Symptoms:** the first page load after a quiet period is slow or fails once; `/health/ready` fails for up to a minute, then recovers. EF Core's retry on failure hides most of it.

**Where to look:**

```bash
az sql db show -g rg-coursesmith-prod -s sql-coursesmith-pv7002 -n breakpoint --query status -o tsv   # Online / Paused / Resuming
```

In the portal (database → Overview), also check the **free amount remaining** for the month.

| Status | Meaning | Fix |
|---|---|---|
| `Resuming` | waking up | wait a minute and retry; nothing is broken |
| `Paused` for a long time and requests fail | the monthly free vCore seconds are used up: with exhaustion behaviour `AutoPause`, the database stays paused until the 1st of next month | wait for the reset. **Never** pick "Continue using database for additional charges": it is irreversible (§13.6) |
| `Online` but slow | something keeps it busy | `failed-requests.kql`, then SQL time by endpoint; make sure nothing polls the database while idle (ADR-034) |

The Slowshop database (`slowshop`) is separate: a load test that exhausts it doesn't touch the control plane's database.

## After an incident

Write a short blameless postmortem in `docs/postmortems/YYYY-MM-DD-<slug>.md`, covering:

- the timeline (detected, by what, mitigated, resolved);
- impact;
- the root cause;
- what made it worse or better;
- follow-ups as issues.

If an alert didn't fire when it should have, or fired for nothing, that is a follow-up too: change the rule in `scripts/ops/create-alerts.sh` and `FULL_CONTEXT.md` §16.3 together.
