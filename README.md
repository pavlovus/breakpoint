# Breakpoint

Find where your web app breaks before your users do. Breakpoint is a load- and performance-testing platform for applications you own: it ramps up virtual users against your API, watches latency and throughput live, and tells you in one sentence how much traffic the app handled within its SLO, where it broke, and whether a release made it slower.

Built with .NET 10, React and Azure. **Test only systems you own or are authorized to test** ([safety design](#safety-design)).

- **Live app:** https://app-breakpoint-pv7002.azurewebsites.net (sign-in required; registration is closed)
<!-- - **Shared demo report (no sign-in):** add the /r/<token> link of a demo run here (F-15) -->
<!-- ![A live run: requests/s and virtual users, latency percentiles with the threshold line](docs/images/live-run.gif) -->

## What it does

- **Proves you own the target, then loads it safely.** A target is tested only after you publish a random token on the site or in its DNS, and every run stays inside hard caps.
- **Runs a scenario and shows it live.** Steps (method, path, headers, body, expected status), stages (ramp virtual users up and down), thresholds (p95, p99, error rate). Charts update every second over SignalR.
- **Writes a report a manager can read.** A verdict and one sentence come first, for example *"Slowshop handled up to ~40 virtual users (~160 req/s) with p95 under 500 ms; above that p95 rose to 1.9 s"*. The capacity point, saturation hint, per-step and error tables and charts follow.
- **Guards releases in CI.** An Azure DevOps stage runs a scenario against the freshly deployed app and fails the pipeline when a threshold is breached. Each run can be compared with its scenario's baseline (per step, regressions > 10 % flagged; the stage can fail on a p95 regression too), shared as a read-only link (also while it still runs), and opened in the target's own App Insights for the same minutes.

## Architecture

```mermaid
flowchart LR
  browser["Browser<br/>React SPA"] -- "REST + cookie auth<br/>SignalR (live charts)" --> api
  pipeline["Azure DevOps<br/>PerfGate: perf-gate.sh"] -- "Bearer CI token" --> api
  subgraph plan1["App Service plan (Linux B1)"]
    api["Breakpoint.Api<br/>control plane: API, SPA, SignalR hub, watchdog"]
  end
  api --> sql[("Azure SQL<br/>breakpoint")]
  api -. OpenTelemetry .-> appi["App Insights<br/>platform"]
  subgraph vm["Ubuntu 24.04 VM"]
    agent["Breakpoint.Agent + Engine<br/>systemd service, outbound only"]
  end
  agent -- "HTTPS pull: jobs, metrics, heartbeats" --> api
  agent == "load (caps, SSRF guard)" ==> shop
  subgraph plan2["Separate App Service plan (B1)"]
    shop["Slowshop.Api<br/>demo target with deliberate bottlenecks"]
  end
  shop --> shopsql[("Azure SQL<br/>slowshop")]
  shop -. OpenTelemetry .-> shopappi["App Insights<br/>target"]
```

- **Control plane** (`Breakpoint.Api`): a modular monolith with the API, the SPA, a SignalR hub and background services (watchdog), on Azure SQL.
- **Agent** (`Breakpoint.Agent`): a separate process on a separate machine, so generating load never competes with the control plane or the target for CPU.
  - It **pulls** jobs over HTTPS. The VM has no inbound ports, and a cancel arrives in the answer to its next metrics post.
  - It sends one histogram per second and step; raw requests are never stored.
- **Engine** (`Breakpoint.Engine`): a pure library (scheduler, HTTP executor, histograms, capacity analysis, safety guards), unit-tested without a network.
- **Slowshop**: the system under test, on its own App Service plan, so load never lands on the plan that hosts the tool.

## Tech stack

| Area | Choices |
|---|---|
| Backend | .NET 10, ASP.NET Core (controllers, Identity cookie auth + antiforgery, custom bearer schemes, rate limiting, ProblemDetails), SignalR, EF Core 10 on Azure SQL |
| Frontend | React 19, TypeScript, Vite, TanStack Query, React Router, React Hook Form + Zod, Recharts, Tailwind CSS |
| Load agent | .NET Worker Service on Ubuntu 24.04 (systemd, `SocketsHttpHandler` with a connect-time guard) |
| Azure | App Service (Linux) ×2, Azure SQL serverless (free offer) ×2, Ubuntu VM, Key Vault, Storage, Log Analytics + App Insights ×2, managed identities, Entra-only SQL auth |
| CI/CD | Azure Pipelines (YAML): build and test, EF migration bundles, deployment jobs with an approval, a VM environment for the agent, the performance gate |
| Observability | OpenTelemetry → Application Insights, scripted alerts, a KQL pack, runbooks |
| Tests | xUnit v3, Testcontainers (SQL Server), WebApplicationFactory, Vitest + Testing Library |

## Safety design

A load tester is a traffic cannon. These rules decide where it may point:

- **Ownership verification.** A target can be tested only after the owner publishes a 256-bit random token at `/.well-known/breakpoint-verification.txt`, or in a DNS TXT record `_breakpoint-verify.<host>`. A record alone would let anyone point their own domain at a stranger's server, so with DNS the site must also answer with a valid certificate for the host. The token is re-checked right before every run, and a verification expires after 30 days.
- **SSRF guard at connect time.** Every connection, from both the agent and the verifier, resolves DNS and checks *each* address before connecting. Refused: loopback, private and CGNAT ranges, link-local (including the Azure instance metadata endpoint `169.254.169.254`), Azure's WireServer `168.63.129.16`, multicast and reserved ranges, and their IPv6 forms. Checking at connect time, not only when the URL is saved, defeats DNS rebinding.
- **No redirects** are followed, by the agent or the verifier.
- **Hard caps,** enforced by both the control plane and the agent: 200 virtual users, 300 requests/s, 600 s per run, one run per agent, 20 runs per user per day.
- **Kill switch:** an admin can cancel every run at once and refuse new ones, from the header of any page. Every run start, cancel, agent, user and token change is audit-logged, and admins read the log in the app.
- **Secret headers:** a target's token can be marked secret. It is encrypted at rest, never sent back to the browser, and decrypted only for the agent that runs the test.
- **Defence in depth on the VM:**
  - the VM has **no managed identity**, so even a failed SSRF check would find no token to steal;
  - an nftables rule drops the agent user's packets to the metadata endpoint and WireServer;
  - the systemd unit is hardened.
- **Rules of engagement.** Microsoft's [security testing rules](https://www.microsoft.com/en-us/msrc/pentest-rules-of-engagement) prohibit denial-of-service testing, and encourage simulating high traffic on your own application hosted on Azure to evaluate its performance and scalability. Breakpoint is built for the second: capacity and SLO testing of your own systems, within the caps above.

## Load model and accuracy

- **Two load models:** the closed one below, and an open one where new users arrive at a planned rate and waiting counts as latency (no coordinated omission).
- **Closed model:** each virtual user sends its steps one after another and waits for each answer. Throughput then follows Little's law, so *requests per second plateauing while virtual users grow* is the signature of saturation, and the report detects it.
- **Known limitation:** a closed model under-reports latency under overload (coordinated omission), because a slow target slows the load down. The report says so, and the open model corrects for it.
- **Percentiles are never averaged.** Each second and step has its own latency histogram, with 3 significant digits. Windows, steps and whole runs come from **merged** histograms, which is exact.
- **Tested against known answers:**
  - against a local server that answers in 100 ms, at 50 virtual users, the measured p50 is within 100–110 ms;
  - the rate cap is never exceeded;
  - every statistic has unit tests with known inputs.

Details: [docs/load-model.md](docs/load-model.md).

## CI/CD and the performance gate

One YAML pipeline ([pipelines/azure-pipelines.yml](pipelines/azure-pipelines.yml)):

1. **Build:** .NET and web lint, typecheck, tests, a vulnerability audit, publishing, EF Core migration bundles.
2. **Deploy:** an approval on the `production` environment, migrations, both web apps, smoke tests.
3. **DeployAgent:** starts the VM, then a deployment job **on the VM** (Environment `agents`) installs the new agent release. Its `deploy.sh` waits for an active run to finish and switches releases with an atomic symlink swap; `rollback.sh` swaps back.
4. **PerfGate:** [`scripts/perf-gate.sh`](scripts/perf-gate.sh) starts the gate scenario through the CI API with a project-scoped token, polls it, prints the summary and fails the build on a breach.
   - Exit codes: 0 passed, 1 thresholds breached, 2 could not judge.
   - On a timeout or a cancelled pipeline, the script cancels its own run, so no load continues without a watcher.

**The demo:**

- Queue the pipeline with **`slowshopRegression`** checked. Slowshop ships a plausible "refactoring" (whole entities plus a `COUNT(*)` per page), and the gate fails.
- Queue it again without the checkbox, and the gate passes.

In a real setup the gate would run against staging before production. Here, Slowshop is the system under test.

## Infrastructure and the Linux agent

- Resources were created with the Azure CLI; [`infra/`](infra/main.bicep) mirrors them in Bicep, and `scripts/ops/infra-what-if.sh` shows any drift.
- Managed identities everywhere: no SQL passwords and no secrets in app settings (Key Vault references).
- The pipeline signs in through a workload-identity service connection scoped to the resource group.
- The agent VM ([deploy/vm](deploy/vm), [runbook](docs/runbooks/vm-setup.md)):
  - set up by an idempotent bootstrap;
  - hardened systemd unit with `LimitNOFILE=65535`;
  - sysctl tuning for many outgoing connections (wider ephemeral port range, `tcp_tw_reuse`);
  - ufw plus the egress guard, SSH by key only, unattended security updates;
  - auto-shutdown at night, to save cost.

## Observability

- Both apps export requests, dependencies, exceptions and structured logs to their own App Insights through OpenTelemetry.
- The control plane adds its own metrics (runs by verdict and failure reason, ingestion time, heartbeat lag) and spans; the agent sends its health, its logs and one span per run, never anything per load request.
- Under load, Slowshop samples at a fixed rate, so a test can't blow the daily ingestion cap.
- Share tokens are redacted from request telemetry.
- **Alerts** ([scripts/ops/create-alerts.sh](scripts/ops/create-alerts.sh)):
  - agent offline, edge-triggered so the nightly VM shutdown doesn't page;
  - control plane 5xx;
  - runs that lost their agent.
- **KQL pack:** [docs/kql](docs/kql). **Incident runbook:** [docs/runbooks/incident.md](docs/runbooks/incident.md).

## Testing

- **Engine unit tests** with known inputs for every statistic (histograms, percentiles, capacity point, saturation, comparisons), and table-driven tests for the SSRF guard.
- **API integration tests** against a real SQL Server in Docker (Testcontainers):
  - auth, lockout, antiforgery, and **owner isolation for every resource**;
  - target verification against a local fake site;
  - the run lifecycle and state machine, concurrent job assignment, the watchdog;
  - CI tokens, baselines and comparisons, share links;
  - a real agent end to end.
- **Agent tests:** a real engine against local servers (latency accuracy, timeouts, rate cap, redirects, cancellation).
- **Script tests:** `perf-gate.sh` against a fake CI API, and the alert script against a fake `az`.
- **Web tests:** Vitest and Testing Library on the pages and their states.
- No test sends traffic outside localhost.

## Slowshop: the bottlenecks

| Endpoint | Problem | What shows it |
|---|---|---|
| `GET /api/products` | healthy baseline; with `Demo__Regression` a slower "refactoring" | the CI gate and the comparison page |
| `GET /api/products/search` | `LIKE '%q%'` on an unindexed column: a scan on every call | rps plateaus, p95 bends; SQL time ≈ request time |
| `GET /api/categories/with-products` | N+1: 51 queries per request | ~51 SQL calls per request in telemetry |
| `GET /api/report` | sync-over-async (`.Result`) | a sudden latency cliff with low CPU; the time is spent outside SQL (thread-pool starvation) |

Root causes, telemetry signatures and fixes: [docs/slowshop-bottlenecks.md](docs/slowshop-bottlenecks.md).

## Limitations and trade-offs

- **The load model:** the default closed model under-reports latency under overload (coordinated omission, above).
- **Scale:**
  - a single agent and a single region;
  - the control plane runs as one instance: SignalR and some signals live in memory, and scale-out would need Azure SignalR Service and a shared store;
  - SQL serves as the run queue, which is right for one agent and low volume.
- **Cost choices:**
  - free-tier serverless SQL pauses when idle, so the first request after a pause waits for it to resume;
  - the agent VM is small (2 vCPU, 4 GB RAM) and off at night.
- **Infrastructure:**
  - one environment, with no staging;
  - Bicep mirrors the resources, but nothing is deployed from it yet;
  - the SQL firewall allows Azure services instead of using Private Endpoints.

## Roadmap

- **Distributed agents:** histograms already merge exactly.
- **Agents on demand:** started by the control plane.
- **Server-side breakdown in the report:** the target's slowest dependencies.
- **Scheduled runs with trend dashboards.**
- **Deployment slots.**
- **Importing scenarios** from OpenAPI or HAR.

## Repository layout

| Path | What it is |
|---|---|
| `src/Breakpoint.Api` | Control plane: ASP.NET Core API, serves the SPA from `wwwroot` |
| `src/Breakpoint.Engine` | Load engine library (scheduler, HTTP executor, histograms, safety guards) |
| `src/Breakpoint.Agent` | Load agent: .NET Worker Service running on a Linux VM |
| `src/Breakpoint.Contracts` | Shared DTOs: agent protocol and scenario model |
| `src/Slowshop.Api` | Demo target with deliberate, switchable bottlenecks |
| `web` | React + TypeScript SPA |
| `tests` | xUnit tests (integration tests run against SQL Server in Docker) |
| `pipelines` | Azure DevOps YAML pipeline |
| `deploy/vm` | Agent VM: bootstrap, systemd units, sysctl, egress guard, deploy/rollback |
| `scripts` | `perf-gate.sh` (CI gate), `publish-agent.sh`, `e2e.sh` (end-to-end test), `ops/` (alerts, infrastructure drift) |
| `infra` | Bicep mirroring the Azure resources |
| `docs` | Runbooks, KQL pack, load model, Slowshop bottlenecks |
| `FULL_CONTEXT.md` | The specification and decision log (ADRs) the project is built from |

## Local development

Prerequisites: .NET 10 SDK (pinned in `global.json`), Node 22+, Docker. On Apple Silicon, enable
*Use Rosetta for x86_64/amd64 emulation* in Docker Desktop (the SQL Server image is x64-only).

```bash
# 1. SQL Server in Docker
cp .env.example .env                      # set a strong MSSQL_SA_PASSWORD
docker compose up -d sql

# 2. Connection strings (user-secrets, never in appsettings)
PW='<the password from .env>'
BP="Server=localhost,1433;Database=breakpoint;User Id=sa;Password=$PW;TrustServerCertificate=True"
SHOP="Server=localhost,1433;Database=slowshop;User Id=sa;Password=$PW;TrustServerCertificate=True"
dotnet user-secrets set ConnectionStrings:Default "$BP" --project src/Breakpoint.Api
dotnet user-secrets set ConnectionStrings:Default "$SHOP" --project src/Slowshop.Api

# 3. Database schema (dotnet-ef is a local tool; the design-time factory needs --connection)
dotnet tool restore
dotnet ef database update --project src/Breakpoint.Api --connection "$BP"
dotnet ef database update --project src/Slowshop.Api --connection "$SHOP"

# 4. Dev accounts (Development only): admin@breakpoint.local (Admin) and user@breakpoint.local (User)
#    are created at startup with this password. Registration is closed by default; admins create other users.
dotnet user-secrets set DevSeed:Password '<12+ chars, upper, lower, digit, symbol>' --project src/Breakpoint.Api
#    user@ also gets a "Demo" project with the local Slowshop as a target and a sample scenario.
#    For "Verify now" to succeed locally, Slowshop must publish the seeded token:
dotnet user-secrets set Verification:Token bpv_dev-seed --project src/Slowshop.Api

# 5. Run
dotnet run --project src/Breakpoint.Api --launch-profile https   # http://localhost:5101
dotnet run --project src/Slowshop.Api                            # http://localhost:5201
cd web && npm ci && npm run dev                                  # http://localhost:5173 (proxies /api)
```

Checks before every commit:

```bash
dotnet build && dotnet test
cd web && npm run lint && npm run typecheck && npm test

# End to end in a browser (about a minute; Docker): the API, an agent and Slowshop, all on this machine
cd web && npx playwright install --only-shell chromium && npm run build && npm run e2e
```

## How this was built

A personal project, built in December 2026. Development was AI-assisted (Claude Code) under explicit review rules: a written specification as the single source of truth, decisions recorded as ADRs, small reviewed commits, and tests for every statistic, authorization rule and safety check. All code was reviewed and is understood by me.

## License

MIT — see [LICENSE](LICENSE).
