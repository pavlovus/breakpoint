# Runbook: the load agent VM

How `vm-bp-agent-01` is set up, how a release gets on it, and how to check that it works. Source of truth for the design: `FULL_CONTEXT.md` §14. All files live in `deploy/vm/`.

| File | Installed to | Purpose |
|---|---|---|
| `bootstrap.sh` | (run from a checkout) | idempotent setup; run again after changing any file below |
| `breakpoint-agent.service` | `/etc/systemd/system/` | the agent as a hardened systemd service |
| `breakpoint-agent-guard.service` + `egress-guard.nft` | `/etc/systemd/system/`, `/etc/breakpoint-agent/` | nftables block of IMDS/WireServer for user `bpagent` |
| `99-breakpoint-sysctl.conf` | `/etc/sysctl.d/99-breakpoint.conf` | network tuning for a load generator |
| `10-breakpoint-sshd.conf` | `/etc/ssh/sshd_config.d/10-breakpoint.conf` | SSH: keys only, no root |
| `99-breakpoint-journald.conf` | `/etc/systemd/journald.conf.d/` | journal size cap |
| `deploy.sh`, `rollback.sh` | `/opt/breakpoint-agent/bin/` | release switch and rollback (§14.3) |
| `cloud-init.yaml` | `--custom-data` of a new VM | runs `bootstrap.sh` on a rebuilt VM |
| `test-deploy.sh` | — | regression test for deploy/rollback (in a throwaway container) |

## 1. Set up (or re-apply) the VM

The VM must be running (it shuts down at 23:00 UTC): `az vm start -g rg-coursesmith-prod -n vm-bp-agent-01`.
If SSH times out, your public IP has probably changed: update the NSG rule `AllowSSHFromPavlo` first, and pass the new address as `ADMIN_SSH_CIDR` below.

```bash
ssh azureuser@57.174.224.32
git clone https://github.com/pavlovus/breakpoint.git ~/breakpoint   # or: git -C ~/breakpoint pull
sudo --preserve-env=SSH_CLIENT ADMIN_SSH_CIDR=88.148.151.79/32 bash ~/breakpoint/deploy/vm/bootstrap.sh
```

`bootstrap.sh` refuses an `ADMIN_SSH_CIDR` that does not contain the address of your current SSH session, so enabling ufw cannot lock you out (`--preserve-env=SSH_CLIENT` is needed because sudo drops that variable; without it the script refuses to run). When the address changes, the old ufw rule stays: remove it with `sudo ufw status numbered` and `sudo ufw delete <n>`.

What it does, and why:

1. **UTC, chrony**: run timestamps come from the control plane, but agent logs and `dmesg` should line up with them.
2. **.NET runtime from Ubuntu's archive**: `dotnet-runtime-10.0` is in `noble-updates`/`noble-security`. No Microsoft feed is needed, and security updates arrive through the same `unattended-upgrades` as the rest of the OS. Only the base runtime is installed: the agent is a worker, not a web app.
3. **SSH**: `sshd` keeps the *first* value it reads for each setting, and reads drop-ins in name order. That is why the file is `10-…`: it must come before the image's `50-cloud-init.conf`. `sshd -t` runs before the reload.
4. **2 GB swap**: the VM has 4 GB of RAM (it was set up with 1 GB, ADR-048). Swap keeps a spike from turning into an OOM kill mid-test; `vm.swappiness=10` keeps it a safety net rather than working memory.
5. **sysctl** (`/etc/sysctl.d/99-breakpoint.conf`):
   - Every outgoing TCP connection holds a local *ephemeral port*. After a connection closes, the side that closed it keeps the port in `TIME_WAIT` for 60 s, so that late packets of the old connection can't be mistaken for a new one.
   - A load generator opens many connections to one destination (`ip:port`), so the default port range 32768–60999 (~28k ports) can run out: `connect()` then fails with *Cannot assign requested address* (`EADDRNOTAVAIL`).
   - `ip_local_port_range = 10240 65535` gives ~55k ports.
   - `tcp_tw_reuse = 1` lets a new *outgoing* connection reuse a port in `TIME_WAIT` when TCP timestamps prove it is safe.
   - The engine also keeps connections alive and pools them (one per virtual user), so in normal runs few ports churn. These settings are the margin for keep-alive being off or a server closing connections.
   - `somaxconn` only matters for listening sockets. It is set for completeness.
6. **`bpagent` user**: a system user with no shell and no home. It owns nothing but its runtime directory.
7. **Layout**: `/opt/breakpoint-agent/releases/<buildId>`, with `current` and `previous` symlinks. Releases are owned by root and read-only to the agent. `/etc/breakpoint-agent/agent.env` is `root:bpagent 0640`: the agent can read the secret but not change it, and other users can't read it.
8. **Egress guard**: an nftables table of its own (`inet breakpoint_agent_guard`). It drops packets from uid `bpagent` to `169.254.169.254` (IMDS) and `168.63.129.16` (WireServer).
   - It is the second layer behind the application's `AddressGuard`, which already refuses these addresses.
   - It lives in its own table and is loaded by its own unit, so ufw's rules and this one never touch each other. The agent unit `Requires=` it, so the agent cannot start without it.
9. **systemd unit**:
   - `Type=notify`: `systemctl start` returns once the host has really started (it calls `UseSystemd()`).
   - `LimitNOFILE=65535`: every socket is a file descriptor, and the default 1024 is too low for a few hundred virtual users. `limits.conf` does not apply to systemd services, so the limit is set in the unit.
   - Hardening: `ProtectSystem=strict`, an empty capability set, no new privileges, and so on. `MemoryDenyWriteExecute` is deliberately left out, because the JIT needs writable and executable memory.
   - `TimeoutStopSec=60` covers the agent's 45 s shutdown, during which it delivers a running test's last metrics.
   - `RuntimeDirectory=` creates `/run/breakpoint-agent/`, which holds the state file that `deploy.sh` reads.
10. **ufw**: deny all incoming traffic except SSH from your address. This is the same rule as the NSG, kept on the VM in case the NSG is ever changed by mistake.
11. **fail2ban** (sshd jail is on by default in Ubuntu), **unattended-upgrades** (security updates daily), **journald** capped at 300 MB / 14 days.

The agent is only started once `agent.env` is filled and a release exists (sections 2 and 3).

## 2. Register the agent and write `agent.env`

Agents are registered by an admin. The Admin → Agents page comes in a later milestone; until then, call the API from the browser console while signed in as the admin on `https://app-breakpoint-pv7002.azurewebsites.net`. The `XSRF-TOKEN` cookie is readable by page scripts on purpose: it is the antiforgery pair the SPA also sends.

```js
const xsrf = document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN=')).split('=')[1];
const r = await fetch('/api/admin/agents', {
  method: 'POST',
  headers: { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  body: JSON.stringify({ name: 'vm-bp-agent-01', region: 'swedencentral' }),
});
console.log((await r.json()).envFile);   // shown once: copy it now
```

On the VM, paste it into the env file. `sudoedit` keeps the file's `root:bpagent 0640` ownership. Never paste the secret into a command line, where it would end up in shell history.

```bash
sudoedit /etc/breakpoint-agent/agent.env
#  Agent__ControlPlaneUrl=https://app-breakpoint-pv7002.azurewebsites.net/
#  Agent__Id=…
#  Agent__Secret=bpa_…
#  APPLICATIONINSIGHTS_CONNECTION_STRING="InstrumentationKey=…;IngestionEndpoint=…"   (optional; quotes: it contains ;)
```

With the connection string of `appi-coursesmith-prod` the agent also reports its health, logs and one span per run there (role `breakpoint-agent`, FULL_CONTEXT §16.1). A VM set up before 2026-12-29 needs `bootstrap.sh` once more for the updated service unit, which stops the exporter from calling the blocked metadata service.

If the secret leaks: rotate it (`POST /api/admin/agents/{id}/rotate`, same headers), paste the new snippet, then run `sudo systemctl restart breakpoint-agent`. The old secret stops working at once.

## 3. Deploy a release

On the laptop (a clean `src`, so the build id names a commit):

```bash
scripts/publish-agent.sh                                   # → artifacts/breakpoint-agent-<buildId>.tar.gz
scp artifacts/breakpoint-agent-<buildId>.tar.gz azureuser@57.174.224.32:/tmp/
ssh azureuser@57.174.224.32 sudo /opt/breakpoint-agent/bin/deploy.sh /tmp/breakpoint-agent-<buildId>.tar.gz <buildId>
```

`deploy.sh` does the following:

1. Waits, at most 10 min, while `/run/breakpoint-agent/state` says `running <runId>`. It never restarts the agent in the middle of someone's test.
2. Extracts the release to `releases/<buildId>`.
3. Switches `current` atomically: `ln -sfn` to a temporary name, then `mv -T`, which is a single `rename(2)`. It also remembers `previous`.
4. Restarts the service and checks that it stays up. If it doesn't, it switches back by itself and fails.
5. Keeps the 3 newest releases, plus whatever `current` and `previous` point to.

Rollback: `sudo /opt/breakpoint-agent/bin/rollback.sh`. It swaps `current` and `previous`, so running it again rolls forward. It does not wait for an active run, because a rollback is usually urgent.

### From the pipeline (Environment `agents`)

On `main`, the `DeployAgent` stage does the same without SSH: it starts the VM (`az vm start`), then a deployment job **on the VM** installs the build's `deploy.sh`/`rollback.sh` into `/opt/breakpoint-agent/bin` and runs `deploy.sh` with the build id. One-time setup:

1. Azure DevOps → Pipelines → Environments → **New environment** `agents` → resource **Virtual machines** → Linux → copy the registration script.
2. Start the VM, SSH in as `azureuser` and paste the script. It installs a small Azure Pipelines agent in `~/azagent` and registers it as a systemd service (`vsts.agent.*`) that runs as `azureuser`. The agent only connects out to `dev.azure.com` over HTTPS, so the NSG needs no new rule.
3. Check that the job can use `sudo` without a password, as `deploy.sh` needs root: `sudo -n true && echo ok`. Azure VMs grant this to the admin user by default.
4. On the first pipeline run, permit the pipeline to use the environment (Azure DevOps asks once).

Trade-off (§14.3): this deployment agent runs on the load VM and takes about 100–150 MB of its 4 GB. It is idle while a test runs, and `deploy.sh` waits for an active run anyway.

Check it: `systemctl status 'vsts.agent.*'` on the VM; the environment shows the VM as online.

## 4. Check that it works

```bash
systemctl status breakpoint-agent                  # active (running), "Application started"
journalctl -u breakpoint-agent -f                  # heartbeats are silent; jobs, runs and errors are logged
cat /run/breakpoint-agent/state                    # idle | running <runId>
cat /proc/$(pidof dotnet)/limits | grep 'open files'   # 65535
sudo nft list table inet breakpoint_agent_guard    # the drop rule; its counter grows if anything tries
sudo -u bpagent curl -m 3 -sS -H Metadata:true 'http://169.254.169.254/metadata/instance?api-version=2021-02-01'
                                                   # must time out (dropped), never answer
sysctl net.ipv4.ip_local_port_range net.ipv4.tcp_tw_reuse
swapon --show; sudo ufw status verbose
```

In the platform: the admin agents list (`GET /api/admin/agents`) shows the agent as online, with its version.

## 5. Run a test from the VM against Slowshop (M3 DoD)

From the browser console as the owner of the "Slowshop smoke" scenario (same `xsrf` as above). The scenario id is in the URL of its editor page.

```js
const h = { 'Content-Type': 'application/json', 'X-XSRF-TOKEN': decodeURIComponent(xsrf) };
const run = await (await fetch('/api/scenarios/<scenarioId>/runs', { method: 'POST', headers: h, body: '{}' })).json();
(await fetch(`/api/runs/${run.id}`)).json();          // Queued → Assigned → Running → Completed
(await fetch(`/api/runs/${run.id}/series`)).json();   // one point per second: requests, errors, p50/p95/p99
await fetch(`/api/runs/${run.id}/cancel`, { method: 'POST', headers: h });   // stops the agent within ~1 s
```

On the VM, while it runs: `ss -s` (established vs TIME_WAIT), `top -H -p $(pidof dotnet)`, `free -h`.

Watchdog check: start a run, then `sudo systemctl kill -s KILL breakpoint-agent` on the VM. Within ~15 s the run is `Failed` / `AgentLost`. systemd restarts the agent 5 s later, and it then takes new work normally.

## 6. Troubleshooting

See `FULL_CONTEXT.md` §14.4 for the cheat-sheet. Typical symptoms:

| Symptom | Likely cause | Look at |
|---|---|---|
| service restarts every 5 s, "Invalid agent configuration" | `agent.env` empty or wrong | `journalctl -u breakpoint-agent -n 50` |
| 401 in the log | secret rotated or agent disabled | admin agents list; paste the new snippet |
| "Cannot assign requested address" | ephemeral ports exhausted | `ss -s`, `sysctl net.ipv4.ip_local_port_range` |
| "Too many open files" | `LimitNOFILE` not applied | `/proc/<pid>/limits`; `systemctl daemon-reload` after editing the unit |
| agent killed, `dmesg` shows OOM | memory at cap load | `free -h`, swap on?, consider a bigger size (ADR-028) |
| deploy waits / aborts | a run is active | `cat /run/breakpoint-agent/state`; cancel it, or wait |
