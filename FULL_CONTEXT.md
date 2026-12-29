# Breakpoint — FULL CONTEXT (single source of truth)

> **Status:** v1.12 — 2026-12-29. **Phase B code merged into `main`** (PR #3, #4; §19.3), **not deployed yet**: the `breakpoint` database used up its free vCore-seconds for December and is paused until 2027-01-01 00:00 UTC, so the migrations could not run. Open: that deployment, the migration identity in Azure, incident drill + postmortem, README video. **M1–M5 done**, the known Phase A gaps closed in code (§19.3): both apps deployed by the Azure DevOps pipeline (with an approval on `production`) and healthy; in production the Slowshop target is verified, the agent on `vm-bp-agent-01` runs scenarios end to end, and a run is watched live and ends in a report that shows the capacity point (§19.3). M5 done: the pipeline deploys the agent to the VM and its performance gate fails on Slowshop's demo regression and passes without it; baselines, the telemetry link, share links, alerts, KQL pack, runbooks and README are in production or in the repo (§19.3). **All Azure + Azure DevOps infrastructure is provisioned** (§13.6); remaining infra tasks are in §13.7.
> **Owner:** Pavlo Vus
> **Working title:** *Breakpoint* — "find where your app breaks before your users do". Check for name conflicts before making the repo public (§24).
> **Rule #1:** This file is the single source of truth. If a decision changes during development, **change this file first** (and add a row to the Decision Log, §22), then change the code.

---

## 0. How to use this file

### 0.1 For me (Pavlo)
- Keep this file at the repo root. Create a short `CLAUDE.md` next to it with one line: *"Read `FULL_CONTEXT.md` fully before doing anything. It is the source of truth. Follow its working agreement (§0.2)."*
- Before each Claude Code session: tell it which milestone/task ID (§19) to work on.
- After each milestone: update the **Progress tracker** (§19.3), the **Decision Log** (§22) and the **Learning notes** (§21.4).
- I must be able to explain **every** line that ends up in `main`. This project exists to close real skill gaps, not to look busy.

### 0.2 Working agreement for Claude Code
1. Read this whole file before starting. Never contradict it silently. If something here is wrong or impossible, stop and propose an edit to this file.
2. Work in **small, vertical increments** (one task ID at a time). Each increment: code + tests + passing build.
3. **Do not add NuGet/npm packages** that are not listed in §6.3 without proposing them first and adding a Decision Log entry.
4. Prefer the **simplest design that satisfies the requirement**. No speculative abstractions, no repository-over-EF wrappers, no MediatR, no AutoMapper (ADR-004).
5. Follow existing conventions in the codebase (naming, folder layout, error handling). Consistency beats personal taste.
6. Every bug fix gets a regression test. Every authorization rule gets an integration test. **Every change to the SSRF guard or target verification gets a test.**
7. **Security is part of correctness.** Never log secrets/PII or target auth headers; never commit secrets; always scope queries by owner; **never let the agent send traffic to a target that is not verified, not public, or above the safety caps** (§4 FR-12, §17).
8. Comments explain **why**, not what. Where a C#/.NET, networking or Azure concept is non-obvious for someone coming from Python/Java/TypeScript, add a short explanation in the PR description / commit message (not in code), so Pavlo can learn from it.
9. After finishing a task: run `dotnet test`, `npm run lint`, `npm run typecheck`, `npm test`; report results honestly; list anything left undone.
10. Commit messages: Conventional Commits (`feat:`, `fix:`, `chore:`, `test:`, `docs:`, `infra:`, `ci:`, `perf:`).
11. Measurement code (`Breakpoint.Engine`) is held to a higher bar: no allocations or locks in the hot path without a reason, no `DateTime.Now` for timing (use `Stopwatch.GetTimestamp`), and every statistic must be covered by a unit test with known input.

---

## 1. Why this project exists

### 1.1 Goal
Build a **production-shaped** portfolio project on **C#/.NET + Azure + Linux** that:
1. Closes my concrete skill gaps for the Bitville Software Developer role (and similar .NET/Azure roles in Finland), where **every part of the stack is used for a real reason**, not as decoration.
2. Produces a **result a non-technical interviewer understands in 30 seconds**: *"this site handles ~250 users, then it slows down — and here is why"*.
3. Remains a **strong long-term portfolio artifact**: deployed, observable, tested, documented, with a real CI/CD pipeline — and a product that a development team would actually use before a release.

### 1.2 Gap → feature mapping (the reason each part exists)

| Gap / job-ad requirement | Where this project covers it |
|---|---|
| C# / .NET backend development | ASP.NET Core control-plane API (controllers, Identity, SignalR, BackgroundServices, Options), .NET Worker Service agent, high-performance `HttpClient`/`SocketsHttpHandler` engine, xUnit tests (§6–§11) |
| TypeScript / JavaScript web development | React + TS SPA: scenario editor, **live charts over SignalR**, reports, run comparison (§12) |
| Azure Web Apps | Control plane **and** the demo target app on Azure App Service (Linux) (§13) |
| Azure SQL | Runs, scenarios, per-second metric rows with histograms; EF Core migrations; managed identity (§7, §13) |
| Azure DevOps | Multi-stage YAML pipeline: build, test, deploy web apps, **deploy the agent to a Linux VM via an Environment**, and a **performance gate** that fails the release when the app got slower (§15) |
| Cloud monitoring | App Insights for the platform itself + correlation with the target's App Insights during a test; KQL, alerts (agent offline, 5xx), health checks (§16) |
| Linux administration & troubleshooting | The load agent runs on an Ubuntu VM: systemd, file-descriptor and ephemeral-port tuning, firewall, `ss`/`journalctl`/`dmesg` troubleshooting under real load (§14) |
| Maintaining & bug-fixing existing apps | The product's purpose: catch performance regressions before a release; demo target with real bottlenecks (N+1, missing index, sync-over-async) found via telemetry; runbooks; incident drill (§4 FR-13, §16.5) |
| AI-assisted development | Built with Claude Code under explicit rules (§0.2). (AI product features are optional, Phase C.) |
| Security mindset | Target ownership verification, SSRF protection incl. Azure IMDS, safety caps, hashed API/agent keys (§17) |
| Customer-facing work | Reports written for humans ("capacity statement"), shareable read-only report links, CI gate for teams (§4) |

### 1.3 What this project is NOT
- **Not a DoS tool.** It only sends traffic to targets whose ownership was verified, with hard caps on users, request rate and duration (FR-12). It answers "where does my app stop meeting its SLO?", not "how do I knock it over?".
- Not a k6/JMeter/Azure Load Testing competitor. It is a deliberately scoped tool that I can explain end-to-end.
- Not distributed or multi-region in Phase A (one agent). Distribution is an extension (§20).
- Not "commercial experience". In interviews it is presented honestly as a personal project built in Dec 2026 (§21).

---

## 2. Product idea

**Breakpoint** is a small web platform for **load and performance testing of web applications you own**. A user:
1. adds a **target** (e.g. `https://myapp.azurewebsites.net`) and **proves ownership** by publishing a verification file;
2. describes a **scenario** — a sequence of HTTP requests a virtual user performs — plus a **load profile** (ramp from 10 to 200 virtual users over 5 minutes) and **thresholds** (p95 < 500 ms, errors < 1%);
3. starts a **run**: a load **agent** on a Linux VM executes it while the user watches **live charts** (requests/s, latency percentiles, errors, active users);
4. gets a **report** in plain language: pass/fail against thresholds, the **capacity point** ("kept p95 under 500 ms up to ~180 users / ~240 req/s; beyond that latency grew sharply"), slowest steps, error breakdown, and a **comparison with a baseline run**;
5. plugs the same scenario into **CI**: an Azure DevOps stage starts a run after deployment and **fails the pipeline if performance regressed**.

The repo also contains **Slowshop** — a small demo shop API with deliberate, switchable bottlenecks — so the whole story can be demonstrated on infrastructure I own.

### 2.1 Roles

| Role | Can do |
|---|---|
| **Admin** (me) | Everything + register/rotate/disable agents, global kill switch, see all runs, manage users |
| **User** | Own projects: targets, scenarios, runs, reports, CI tokens, share links |
| *(anonymous)* | Open a **shared read-only report** link (SHOULD, FR-08) |

Phase A: **registration closed** — accounts are created by Admin (abuse prevention, ADR-027). Phase B (F-22, ADR-054): open registration with email confirmation + quotas exists, switched off unless `Registration__Enabled=true`.

### 2.2 Core user stories
- **US-1** As a User, I add a target URL and verify that I own it, so that the platform agrees to load-test it.
- **US-2** As a User, I create a scenario with ordered HTTP steps, a ramp load profile and thresholds.
- **US-3** As a User, I start a run and watch live charts; I can stop it at any moment.
- **US-4** As a User, I read a report that tells me in plain words whether the app met the thresholds and where its capacity point is.
- **US-5** As a User, I compare a run with a baseline and see what got slower.
- **US-6** As a User, I create a CI token and add a pipeline stage that fails the release when thresholds are breached.
- **US-7** As an Admin, I register an agent, see whether it is online, and can stop all traffic immediately.
- **US-8** As a viewer of a shared link, I see a run report without logging in (read-only).

---

## 3. Scope (MoSCoW) and phases

**Phase A = MVP for the interview (code freeze Mon 14.12 18:00).** **Phase B** = 1–2 weeks after. **Phase C** = extensions backlog (§20).

| ID | Feature | Priority | Phase |
|---|---|---|---|
| F-01 | Accounts & login (cookie auth), Admin/User roles, closed registration | MUST | A |
| F-02 | Projects with owner isolation | MUST | A |
| F-03 | Targets + ownership verification via **HTTP file**; re-check before each run | MUST | A |
| F-04 | Scenario editor: steps, ramp profile, thresholds, validation, safety caps | MUST | A |
| F-05 | Runs: queue, assignment, state machine, cancel, watchdog | MUST | A |
| F-06 | Load agent on Ubuntu VM (closed model, ramp, timeouts, error classes, per-second histograms) | MUST | A |
| F-07 | Live run view via SignalR (RPS, p50/p95/p99, errors, active VUs) | MUST | A |
| F-08 | Report: summary, threshold verdict, capacity point, per-step table, error table | MUST | A |
| F-09 | CI performance gate: API tokens + endpoint + pipeline stage used in **my own** pipeline | MUST | A |
| F-10 | Slowshop demo target with switchable bottlenecks + its own App Insights | MUST | A |
| F-11 | Platform safety: SSRF guard (incl. IMDS), caps, global kill switch, audit log | MUST | A |
| F-12 | Platform observability: telemetry, health checks, alert "agent offline" + 5xx | MUST | A |
| F-13 | Baseline comparison (run A vs run B) | SHOULD | A |
| F-14 | Link from report to the target's App Insights for the run's time window | SHOULD | A |
| F-15 | Shareable read-only link to a run: live while it is active, then its report (unguessable, revocable) | SHOULD | A/B |
| F-16 | Step-to-step value extraction (e.g. token from login response → header of later steps) | SHOULD | B |
| F-17 | DNS TXT verification (in addition to HTTP file) | SHOULD | B |
| F-18 | Target auth headers stored encrypted (Data Protection) and masked in UI (built 2026-12-29) | SHOULD | B |
| F-19 | Open-model load (constant arrival rate) | SHOULD | B |
| F-20 | Agent telemetry to App Insights (role `breakpoint-agent`) | SHOULD | B |
| F-21 | Run history trend chart per scenario | COULD | B |
| F-22 | Open registration + email confirmation + quotas | COULD | B |
| F-23 | PDF/Markdown report export | COULD | B |
| F-24 | Everything in §20 | WON'T (now) | C |

**Cut order if behind schedule** (cut from the bottom up): F-15 → F-14 → F-13 → live chart polish (keep raw numbers) → per-step table (keep totals). **Never cut:** F-03 verification, F-11 safety, F-09 CI gate, F-10 demo target — the demo story depends on them.

### 3.1 Definition of Done for the MVP (Phase A)
1. On the production URL I log in, add Slowshop as a target, verify it, create a ramp scenario and start a run.
2. Live charts update every second; I can cancel; the run ends in a correct terminal state.
3. The report shows threshold verdict, capacity point and per-step/error breakdown that match what the charts showed.
4. The Azure DevOps pipeline deploys everything and runs the performance gate; turning on Slowshop's regression flag makes the gate **fail**, turning it off makes it **pass**.
5. A request to a non-verified, private or IMDS address is refused (tests prove it).
6. All MUST acceptance criteria marked [T] are covered by passing automated tests in CI.

---

## 4. Functional requirements (the specification)

Acceptance criteria marked **[T]** must have an automated test.

### FR-01 Authentication & accounts
- AC1 [T] Login with email + password (ASP.NET Core Identity, cookie auth); lockout after 5 failed attempts for 10 min; login endpoint rate-limited.
- AC2 [T] Registration is closed by default; Admin creates users via API/UI (`POST /api/admin/users`).
- AC3 [T] Antiforgery on all unsafe methods called from the SPA.
- AC4 Dev seed: Admin + one User + Slowshop target (verified only in Development) + sample scenario.
- AC5 [T] `GET /api/auth/me` returns 401 for anonymous requests; SPA redirects to login.
- AC6 [T] (F-22, ADR-054) With `Registration__Enabled=true`: `POST /api/auth/register { email }` sends a link (same answer whether or not the address has an account; one message per address in 5 min, a daily total, a per-IP limit), `POST /api/auth/register/complete { token, displayName, password }` creates the account and signs in. The token (24 h, encrypted, after the `#` of the link) holds the address; nothing is stored before the link is used. The API refuses to start half configured.
- AC7 [T] (F-22) Admin disables/enables an account (`POST /api/admin/users/{id}/disable|enable`, not the own one): active runs stop and CI tokens fail at once, sessions end within a minute, the data stays.
- AC8 [T] (F-22) Quotas (`Quotas__*`): 20 projects per user, 20 targets and 50 scenarios per project → 409. The daily run quota counts audit entries, so deleting a project does not reset it.
- AC9 [T] (ADR-064) Forgotten password: a link with a one-time token opens `/reset-password`, where its holder chooses a new password; sessions end within a minute, a lockout after wrong passwords ends, a disabled account stays disabled. With `Email__SmtpHost` set people ask for the link themselves (`POST /api/auth/password-reset { email }`, 1 h, always 202 whether or not the address has an account); an Admin can always make one (`POST /api/admin/users/{id}/password-reset-link`, 24 h, shown once, audited).

### FR-02 Projects & isolation
- AC1 A User owns projects; a project contains targets, scenarios, runs, CI tokens.
- AC2 [T] A User never reads or modifies another user's project resources (404, not 403, to avoid leaking existence). Isolation test **per resource type**.
- AC3 Admin can read all projects (audit purposes), cannot silently modify them (actions logged).

### FR-03 Targets & ownership verification
- AC1 A target is an **origin**: scheme + host + port (`https://app-slowshop-pv7002.azurewebsites.net`). Paths are defined in scenario steps.
- AC2 [T] Only `https` targets in Production (`http` allowed in Development for local testing). Ports 443/80 only in Phase A.
- AC3 [T] On creation the platform generates a random verification token (≥128 bits). The user publishes a file at `<origin>/.well-known/breakpoint-verification.txt` whose content contains the token. `POST /targets/{id}/verify` fetches it (no redirects, 5 s timeout, max 1 KB) and marks the target **Verified** with timestamp.
- AC4 [T] Verification expires after 30 days. **Before every run start** the control plane re-fetches the file; if it is missing or the token differs, the run is refused with a clear message (ownership can change).
- AC5 [T] The verification fetch goes through the same SSRF guard as load traffic (FR-12).
- AC6 [T] (F-17, ADR-052) Alternative: a DNS TXT record `_breakpoint-verify.<host>` that contains the token, **and** the origin answers over HTTPS with a valid certificate for the host. The owner picks the method; the re-check before a run uses the one the target was verified with. Not available for IP addresses.
- AC7 UI shows exact instructions (file path + content) and a "Verify now" button with a human-readable error ("file returned 404", "token mismatch").

### FR-04 Scenarios
- AC1 A scenario belongs to a target and contains:
  - **steps** (1–10): `name`, `method` (GET/POST/PUT/PATCH/DELETE), `path` (+ query), `headers` (max 10), `body` (JSON/text, max 16 KB), `expectedStatus` (default: 2xx/3xx), `thinkTimeMs` (0–10 000);
  - **load model**: `Closed` (default) or `Open` (F-19, ADR-051);
  - **load profile**: ordered **stages** `{ durationSeconds, targetVirtualUsers, targetArrivalsPerSecond }` (linear ramp from the previous level; 1–10 stages; the closed model uses the virtual users, the open one the arrivals); total duration ≤ 600 s;
  - **request timeout** (default 10 s, max 30 s);
  - **http2** (default off): send the requests over HTTP/2 instead of HTTP/1.1 (ADR-059);
  - **thresholds**: `p95LatencyMs` and/or `p99LatencyMs`, `maxErrorRatePercent`; each step can have the same three limits for itself (ADR-057).
- AC2 [T] Validation: path must start with `/` and cannot change the origin (no absolute URLs, no `//host`), header names validated (no `Host`, `Content-Length`, `Connection`, `Transfer-Encoding`), caps from FR-12 enforced, total duration ≤ 600 s.
- AC3 [T] Scenario edits never change past runs: a run stores an **immutable JSON snapshot** of the scenario it executed (ADR-006, reused).
- AC4 Scenario editor UI: form for steps and stages, live preview of the load profile as a small chart, JSON view (read-only in Phase A).
- AC5 [T] (F-18, ADR-046) Header values marked "secret" are encrypted at rest (scenario and run snapshot) and never sent back to the browser: the API answers an empty value plus an opaque `secretId`. Saving with an empty value and that `secretId` keeps the stored secret; a new value replaces it. After a change of target the secret must be entered again, so an existing secret can never be redirected to another host. Only the job handed to the agent holds the plain value. Never logged; never included in shared reports.
- AC6 [T] (F-16, ADR-050) A step can **extract** up to 5 values from its response, `{ name, source: JsonBody | Header, expression }`: a JSON path (`data.items[0].id`) or a header name. Later steps use them as `{{name}}` in the path, header values and body (at most 20 per step). Only values extracted by an **earlier** step are accepted. Values live for one iteration of one virtual user and are never logged or reported.

### FR-05 Runs (lifecycle)
- AC1 States: `Queued → Assigned → Running → Completed | Failed | Cancelled | TimedOut`. Transitions only forward — the one exception is the watchdog's single `Assigned → Queued` re-queue (AC5); enforced in one place (`RunStateMachine`) with optimistic concurrency (`rowversion`).
- AC2 [T] `POST /runs` (start): checks ownership, scenario validity, target verification re-check (FR-03 AC4), user quota (max 20 runs/day in Phase A), and that the global kill switch is off. Creates the snapshot and queues the run.
- AC3 [T] One agent executes **one run at a time**. Assignment is atomic (`UPDATE ... WITH (UPDLOCK, READPAST)` or equivalent) so two agents can never take the same run (future-proof for F-distributed).
- AC4 [T] Cancel: User (or Admin, or kill switch) sets `CancelRequested`; the agent learns it in the response to its next metrics post (≤ 2 s) and stops; final state `Cancelled`.
- AC5 [T] Watchdog `BackgroundService`: `Assigned` without agent acknowledgement in 30 s → back to `Queued` (once) then `Failed(AgentDidNotStart)` (or `Cancelled` if a cancel was requested); `Running` without metrics for 15 s → `Failed(AgentLost)`; a running run older than its planned duration + 120 s → `TimedOut` and cancel sent; a run still `Queued` after 30 min (no agent online) → `TimedOut`, so an agent coming back days later never starts stale load. An agent asking for a new job while one of its runs is still `Running` proves it restarted: that run becomes `Failed(AgentLost)`. One still `Assigned` sent no traffic yet (the agent may have restarted, or the job response was lost on the way): it is released by the same rule as the 30 s timeout (back to `Queued` once, so the agent usually gets it again on that same poll).
- AC6 Run list per project with status, duration, verdict, label (e.g. commit SHA), trigger (`Manual`/`CI`).
- AC7 Audit log entry for every run start/stop/cancel with user, target, planned load.

### FR-06 Load agent execution
- AC1 The agent is a .NET Worker Service on Linux that **pulls** work over HTTPS from the control plane (no inbound ports on the VM, ADR-020).
- AC2 **Closed model** (Phase A): N virtual users (VUs), each runs the scenario steps in a loop (step → wait for response → think time → next step). The scheduler ramps N linearly according to the stages; ramp-down stops VUs gracefully at iteration boundaries (max 5 s), then cancels in-flight requests.
- AC2a [T] **Open model** (F-19, ADR-051): new users arrive at the planned rate, whatever the target does; each goes through the steps once. At most `maxVirtualUsers` are in progress; when all are busy, an arrival waits for a free one and its first request is timed from its **planned** arrival.
- AC3 [T] Each request is timed with `Stopwatch.GetTimestamp()` from just before `SendAsync` until the **response body is fully read** (body is read and discarded, capped at 1 MB; bigger bodies count as completed at the cap and are flagged).
- AC4 [T] Outcome classification per request: `Success` (expected status), `HttpError` (4xx/5xx or unexpected status, by status code), `Timeout`, `ConnectionError` (refused/reset/DNS), `Cancelled` (excluded from stats), `BodyTooLarge`, `ExtractionError` (expected status, but a value of FR-04 AC6 is missing; an error). When a step with extractions does not deliver its values, whatever the reason, the iteration ends after its think time: later steps are never sent with a missing value.
- AC5 [T] Per second and per step the agent aggregates: request count, outcome counts, status-code counts, and a **latency histogram** (microsecond resolution, 1 µs–60 s, 3 significant digits). Raw per-request data is **never** stored (ADR-022).
- AC6 Every ~1 s the agent posts a metrics batch (sequence number, second index, active VUs, per-step aggregates with encoded histograms). Failed posts are retried with the same sequence number (idempotent on the server); if the control plane is unreachable for > 20 s the agent stops the run (safety: no unsupervised load).
- AC7 [T] Safety caps enforced **again inside the agent** (defense in depth): max VUs, max requests/s (token bucket), max duration, allowed origin only, SSRF guard on every new connection.
- AC8 `HttpClient` configuration: one shared `SocketsHttpHandler` per run with `MaxConnectionsPerServer` = max VUs, `PooledConnectionLifetime` 2 min, `AllowAutoRedirect = false`, `UseCookies = false` (Phase A), automatic decompression on, `ConnectCallback` with SSRF guard. Rationale and alternatives in §9.

### FR-07 Live run view
- AC1 SignalR hub `/hubs/runs`; a client joins group `run:{id}` only after an ownership check. Viewers of a share link don't use the hub: their page asks the public endpoint every 5 s (AC5 of FR-08, ADR-058).
- AC2 Every processed metrics batch is broadcast: `{ second, activeVUs, rps, errorRate, p50, p95, p99 }` (whole run) + per-step rps/p95.
- AC3 Charts: (1) requests/s and active VUs, (2) p50/p95/p99 latency with threshold line, (3) error rate. Updates without reloading; late joiners get the history via REST first, then the stream.
- AC4 "Stop run" button with confirmation; status badge; elapsed/planned time.

### FR-08 Results & report
- AC1 [T] On completion the control plane merges all per-second histograms (never averages percentiles) and stores the run summary: total requests, rps avg/max, error rate, p50/p90/p95/p99/max overall and per step, status-code breakdown, outcome breakdown.
- AC2 [T] **Threshold verdict**: Passed / Failed with the list of breached thresholds and the measured values. Cancelled/failed runs have verdict `Inconclusive`.
- AC8 [T] (ADR-057) **Step limits** are checked against that step's own totals, next to those of the whole run: one missed limit fails the run. A step that sent no request misses its limits ("no requests"). The capacity point, the live view and the chart lines use the limits of the whole run only; the sentence names missed step limits after it.
- AC3 [T] **Capacity point** (heuristic, §11): highest load level (VUs and rps) whose 10-second windows still met the thresholds, the first level where they were breached for ≥ 2 consecutive windows, and a **saturation hint** when rps stops growing while VUs grow. Shown as one plain-language sentence plus markers on the charts.
- AC4 Per-step table (requests, errors, p50/p95/p99) sorted by p95 desc; error table (outcome/status, count, first seen second).
- AC5 (SHOULD, F-15) Share link: `GET /r/{token}` read-only page; token ≥128 bits, revocable, excludes headers/bodies of the scenario. Token `bps_<256-bit base64url>`, shown once (only its hash is stored); creating a new link revokes the previous one. A link can be made at any time after the start; while the run is active the view shows the live numbers and charts, refreshed every 5 s, and turns into the report at the end (ADR-058). [T] The shared view holds the report, the charts and the thresholds, plus scenario name, target origin, label and times. It never holds the scenario snapshot, the run's error text, user/agent/project ids or the telemetry link (ADR-041).
- AC6 (SHOULD, F-14) "Open target telemetry" link to the target's App Insights for `[start-1min, end+1min]` if the user configured an App Insights resource on the target. The user enters the component's **resource id** (validated: `/subscriptions/{guid}/resourceGroups/{rg}/providers/microsoft.insights/components/{name}`), never a URL; the server builds a link to `portal.azure.com` only (Logs with a ready query over `requests` + `dependencies` by operation for that window). The link is not part of the report itself, so a shared report never shows it (ADR-040).
- AC7 [T] (F-23, ADR-053) Export: "Download Markdown" (verdict, sentence, thresholds, totals, steps, errors) and "Print / save as PDF" (print styles: light, no controls) on the run page and on the shared page. An export holds nothing the page doesn't show.

### FR-09 Baseline comparison (SHOULD)
- AC1 A User marks a run as **baseline** for a scenario.
- AC2 [T] Comparison page/endpoint: deltas in % for p50/p95/p99, rps, error rate, overall and per step; regressions > 10% highlighted. Steps are matched by name (a step in only one run is listed as such). Higher latency or error rate is worse, lower rps is worse. When the baseline value is 0 the change is undefined: for the error rate, ≥ 0.1 % in the compared run counts as a regression; for the others it is shown without a verdict (ADR-039).
- AC4 Only a **Completed** run of an existing scenario can be the baseline; at most one per scenario (marking another replaces it). Both compared runs must have ended; comparing runs of different scenarios is allowed but flagged.
- AC3 [T] (ADR-056) The CI gate can also fail on a regression against the baseline: `GET /api/ci/runs/{id}?maxP95RegressionPercent=15` adds `baseline { runId, p95Ms, changePercent, maxRegressionPercent, passed, scenarioChanged }` once the run ended, and `perf-gate.sh` asks for it when `PERF_GATE_MAX_P95_REGRESSION` is set. Whole-run p95, exact values, limit inclusive. No baseline = nothing to compare = passed. The run's stored verdict stays what its thresholds say.
- AC5 [T] (F-21) Trend: the scenario page shows p95 latency and requests/s of its last 50 completed runs, oldest first, with the baseline and the current p95 limit marked, and the same numbers as a table that links to each run. Runs count as they ran, whatever the scenario says now.

### FR-10 CI integration — performance gate
- AC1 [T] A User creates **CI tokens** per project (`bp_<prefix>_<secret>`); shown once; stored as SHA-256 hash; revocable; last-used timestamp. Scope: start/read runs in that project only.
- AC2 [T] `POST /api/ci/runs` `{ scenarioId, label }` with `Authorization: Bearer <token>` starts a run (same checks as FR-05 AC2); `GET /api/ci/runs/{id}` returns status, verdict and report URL.
- AC3 `scripts/perf-gate.sh` (bash + curl + jq): start → poll every 5 s → print summary → exit `0` (Passed), `1` (Failed thresholds), `2` (Inconclusive/error). Timeout = planned duration + 3 min. On timeout, or when the pipeline cancels the step (SIGINT/SIGTERM), it cancels its run first. Transient poll errors (network, 5xx, 429) are retried until the timeout; a refused start or a 401/404 ends it at once. Usage: `BREAKPOINT_URL=… BREAKPOINT_CI_TOKEN=… perf-gate.sh <scenarioId> [label]`; the token is passed to curl on stdin, never on the command line.
- AC4 My own pipeline uses it in stage `PerfGate` against Slowshop after deployment (§15.2). The CI token is a **secret pipeline variable**.
- AC5 Demo: Slowshop app setting `Demo__Regression=true` → gate fails; `false` → gate passes. Documented in README.

### FR-11 Agent management
- AC1 Admin registers an agent (name, region label) → gets `agentId` + secret **once**; stored hashed.
- AC2 [T] Agent endpoints require `Authorization: Agent <agentId>.<secret>`; disabled agents get 401; secret rotation invalidates the old one.
- AC3 Heartbeat every 10 s with version, CPU %, memory, open sockets; agent shown Online if last heartbeat < 30 s.
- AC4 Agents page: status, version, last heartbeat, current run.

### FR-12 Platform safety & abuse prevention (MUST — non-negotiable)
- AC1 [T] **Caps** (Phase A, configurable via Options, enforced in control plane and agent): max **200 VUs**, max **300 requests/s**, max **600 s** duration, max **1 concurrent run** per agent, max 20 runs/day/user.
- AC2 [T] **SSRF guard** (`Breakpoint.Engine.Safety.AddressGuard`): after DNS resolution, at connect time (`ConnectCallback`), refuse loopback, private (RFC 1918), CGNAT `100.64.0.0/10`, link-local `169.254.0.0/16` (**includes Azure IMDS 169.254.169.254**), `168.63.129.16` (Azure platform/WireServer), multicast, broadcast, reserved/documentation ranges, `0.0.0.0/8`, and IPv6 equivalents (`::1`, `fc00::/7`, `fe80::/10`, IPv4-mapped forms). Checking at connect time (not only at validation) defeats **DNS rebinding**.
- AC3 [T] No redirects followed by the agent or the verifier.
- AC4 [T] **Global kill switch** (Admin): immediately cancels all running runs and refuses new ones.
- AC5 Every run start is audit-logged (who, target, planned VUs/duration).
- AC6 UI and README state the rules: test only systems you own or are authorized to test; the Microsoft Cloud penetration testing rules prohibit DoS testing, and Breakpoint is designed for capacity/SLO testing within caps (ADR-026).

### FR-13 Slowshop — demo target (MUST)
A deliberately simple ASP.NET Core API with its own free Azure SQL DB and its own App Insights.
- `GET /api/products?page=` — fast, indexed, projection (baseline "healthy" endpoint).
- `GET /api/products/search?q=` — **slow by design**: `LIKE '%q%'` scan on an unindexed column → shows DB-bound degradation.
- `GET /api/categories/with-products` — **N+1 query** (lazy per-category queries) → many dependency calls in App Insights.
- `POST /api/orders` — DB write with transaction.
- `GET /api/report` — **sync-over-async** (`.Result`) under load → thread-pool starvation (latency explodes non-linearly).
- `Demo__Regression=true` adds a realistic regression (e.g. removes the projection / adds an extra query on `/api/products`) to demonstrate the CI gate.
- `/.well-known/breakpoint-verification.txt` served from configuration (`Verification__Token`).
- `/health/ready`.
- Each bottleneck has a "fixed" variant documented in `docs/slowshop-bottlenecks.md` (what telemetry shows, root cause, fix) — this is interview material.

### FR-14 (COULD, Phase C) AI explanation
"Explain this report" — sends only aggregated numbers (never URLs with secrets/headers) to an LLM and returns hypotheses ("latency grows with load while rps plateaus → saturation; check DB dependency duration in App Insights"). Feature-flagged; fake provider in tests.

---

## 5. Non-functional requirements

| Area | Requirement |
|---|---|
| Measurement accuracy | Agent overhead small enough not to distort results: [T] against a local test server with fixed 100 ms delay at 50 VUs, measured p50 within **100–110 ms**. Agent CPU < 80 % at cap load on the chosen VM size — otherwise results are flagged "agent saturated" in the report. |
| Agent capacity | Sustain the caps (200 VUs / 300 rps) on the VM size in §13.6 (`Standard_D2ls_v5`, ADR-048) with p99 agent-side overhead < 5 ms (measured in M3). |
| Control plane performance | Metrics ingestion of 1 batch/s per run in < 100 ms p95; report page < 1 s for a 10-min run. |
| Reliability | Idempotent metrics ingestion (sequence numbers); watchdog for lost agents; safe stop when control plane unreachable; no stuck runs. |
| Security | §17 checklist mandatory; FR-12 non-negotiable. |
| Observability | Every request traced; structured logs with `TraceId`/`RunId`; custom metrics; alerts (§16). |
| Accessibility | Semantic HTML, keyboard navigation, labels; charts have a data table alternative ("Show numbers"). |
| Maintainability | Vertical-slice folders in the API, engine logic isolated in a pure library, ADRs, runbooks; no dead code. |
| Cost | Within the Free Trial credit ($200, ends ~2027-01-07): 2× B1 plans, 1 small VM, free SQL, LRS storage, capped logs. VM deallocated when not needed (§13.5). |
| Legal / fair use | Only verified targets; caps; Microsoft Cloud penetration testing rules of engagement respected (no DoS testing) (ADR-026). |
| Data protection | Minimal PII (email, display name). Target secrets never logged. Response bodies never stored. |

---

## 6. Architecture

### 6.1 Overview

```
                         ┌───────────────────────────── Azure App Service (Linux, B1) ─────────────────────────────┐
 Browser (React SPA) ───►│ Breakpoint.Api  (control plane, one deployable)                                         │
   ▲  REST + cookies     │  - Controllers: auth, projects, targets, scenarios, runs, reports, ci, agent, admin     │
   └── SignalR (live) ◄──│  - SignalR hub /hubs/runs                                                               │
                         │  - BackgroundService: RunWatchdog (also histogram retention, ADR-047)                     │
 Azure DevOps ──────────►│  - /api/ci/* (Bearer CI token)          - serves SPA from wwwroot                       │
  (perf-gate.sh)         └───────────────┬───────────────────────────────┬──────────────────────────────────────────┘
                                         │ EF Core (managed identity)    │ OTel → App Insights (appi-coursesmith-prod)
                                         ▼                               
                                Azure SQL DB `breakpoint`         Blob (Data Protection keys, later exports)
                                         ▲
             HTTPS pull: /api/agent/*    │  (agent auth: Agent <id>.<secret>)
                         ┌───────────────┴──────────────┐
                         │ Ubuntu VM — Breakpoint.Agent │  systemd service, outbound only
                         │  Breakpoint.Engine (load)    │
                         └───────────────┬──────────────┘
                                         │ load traffic (HTTPS, caps, SSRF guard)
                                         ▼
                         ┌───────────────────────────── separate App Service plan (B1) ────────────────────────┐
                         │ Slowshop.Api (demo target)  → Azure SQL DB `slowshop`, own App Insights (appi-slowshop)│
                         └─────────────────────────────────────────────────────────────────────────────────────┘
```

### 6.2 Key architectural choices (details in §22)
- **Control plane = modular monolith** (ADR-001): API + SPA + hub + background services in one App Service app.
- **Agent is a separate process on a separate machine** (ADR-020): generating load from the same machine as the control plane or the target would distort measurements and starve the control plane.
- **Pull-based agent protocol over HTTPS** (ADR-020): no inbound ports on the VM, works through NAT/firewalls, same pattern as Azure Pipelines agents; cancellation piggybacks on metrics responses.
- **Pure engine library** `Breakpoint.Engine` (scheduler, executor, histogram, safety): testable without network/Azure, reused by the agent and by tests.
- **Per-second aggregated histograms, no raw request storage** (ADR-022): bounded storage, exact percentile merging, fits the free SQL tier.
- **Closed model first, open model later** (ADR-021), with coordinated omission documented as a known limitation.
- **Demo target on its own App Service plan** (ADR-024): load must not hit the plan that hosts the control plane.
- **SQL used as the run queue** (ADR-007 reused): one agent, low throughput; Service Bus would add cost and moving parts.
- **Cookie auth + antiforgery** for the SPA (ADR-003); **hashed bearer tokens** for CI; **hashed agent keys** for agents.
- **Managed identity** for SQL/Blob/Key Vault from App Service (ADR-008). The VM has **no managed identity** (ADR-025): even if SSRF protection failed, IMDS would return no useful token.
- **EF migration bundle** run by the pipeline, never at startup in Production (ADR-005).
- **No containers for our own deployables** (ADR-032): web apps as code on App Service, agent as a systemd service; Docker only for SQL Server locally and in tests.

### 6.3 Technology stack (pinned list — additions need an ADR)

**Backend (.NET 10 LTS)**
- ASP.NET Core 10: controllers, ProblemDetails, rate limiting, antiforgery, health checks, `Microsoft.AspNetCore.OpenApi`, **SignalR** (built in)
- `Microsoft.AspNetCore.Identity.EntityFrameworkCore`
- `Microsoft.EntityFrameworkCore.SqlServer`, `Microsoft.EntityFrameworkCore.Design` (+ `dotnet-ef` as a **local tool** pinned in `.config/dotnet-tools.json`; run `dotnet tool restore`, ADR-029)
- `Azure.Identity`, `Azure.Storage.Blobs`, `Azure.Extensions.AspNetCore.DataProtection.Blobs` (+ `.Keys` for Key Vault key wrapping, SHOULD) — **verify package names for .NET 10**
- `Azure.Monitor.OpenTelemetry.AspNetCore` (control plane, Slowshop); `Azure.Monitor.OpenTelemetry.Exporter` (agent, SHOULD)
- `Microsoft.Extensions.Hosting` / `Microsoft.Extensions.Hosting.Systemd` (agent as systemd service: `UseSystemd()`)
- Latency histogram: **own log-linear histogram** in `Breakpoint.Engine` (`LatencyHistogram`, ADR-033) — the `HdrHistogram` NuGet package has not been updated since 2017.
- `DnsClient` (TXT verification, F-17)
- `Scalar.AspNetCore` (dev-only API UI)

**Tests**
- **xunit.v3** on **Microsoft.Testing.Platform** (`global.json` `test.runner`; .NET 10 SDK no longer runs xunit.v3 through VSTest), `Microsoft.Testing.Extensions.CodeCoverage`, `Microsoft.AspNetCore.Mvc.Testing`, `Testcontainers.MsSql`; **plain xUnit asserts** (FluentAssertions 8 is commercially licensed) — ADR-030.
- All NuGet versions pinned centrally in `Directory.Packages.props` (Central Package Management).
- Agent/engine tests against an in-process Kestrel test server with controllable latency/status (`TestTargetServer`).

**Frontend**
- Node 22/24 LTS, React 19, TypeScript 7 (strict + `noUncheckedIndexedAccess`), Vite 8, **oxlint** (the Vite template's linter; ESLint not used) — ADR-030
- React Router, TanStack Query, React Hook Form + Zod (glued by `@hookform/resolvers`), Tailwind CSS
- `@microsoft/signalr`
- Recharts (live charts at 1 point/s × ≤ 600 s is well within its limits; switch to uPlot only if measured slow → ADR)
- `openapi-typescript` 7 with TypeScript 5, in its own package `web/openapi` (ADR-060): `npm run generate:api` writes `web/src/api/schema.ts`; `types.ts` names the types the SPA uses
- Vitest + Testing Library; `@playwright/test` (E2E) with `@axe-core/playwright` (accessibility rules on the pages it visits, ADR-061)
- Visual system (ADR-044): **Archivo** variable font (OFL) self-hosted from `web/src/assets/fonts` (no font package, no font CDN); motion with CSS transitions/keyframes and the browser's View Transitions API (no animation library)

**Infra / Ops**
- Azure: App Service (Linux B1) ×2 plans, Azure SQL (free offer) ×2 DBs, Storage (LRS), Key Vault (RBAC), Log Analytics + App Insights ×2, Action Group + alerts, Ubuntu 24.04 LTS VM (§13.6).
- Azure DevOps: YAML pipelines, Environments (incl. **VM resource** for agent deployment), approvals, secret variables, service connection with workload identity federation.
- Linux: systemd, ufw, unattended-upgrades, fail2ban, sysctl/limits tuning.

### 6.4 Repository layout

```
/FULL_CONTEXT.md  /CLAUDE.md  /README.md  /Directory.Build.props  /Directory.Packages.props  /.editorconfig  /.gitattributes  /global.json
/Breakpoint.slnx                  # XML solution format, the .NET 10 SDK default
/compose.yaml  /.env.example      # local SQL Server (Azurite added when Blob is used)
/.config/dotnet-tools.json        # local tools (dotnet-ef)
/src
  Breakpoint.Api/                 # control plane
    Features/                     # vertical slices
      Auth/  Projects/  Targets/  Scenarios/  Runs/  Reports/  Sharing/  Ci/  Agents/  Admin/
                                  # Runs/ also holds RunsHub, RunWatchdog and HistogramRetention; verification expiry is
                                  #   computed on read and checked at run start, so it needs no background service
    Data/AppDbContext.cs  Data/Entities/  Data/Configurations/  Data/Migrations/  Data/DesignTimeDbContextFactory.cs
    Infrastructure/               # cookie auth + antiforgery, security headers, audit log, kill switch, seeder, telemetry
    Program.cs
  Breakpoint.Contracts/           # DTOs of the agent protocol + scenario model (shared Api ↔ Agent)
  Breakpoint.Engine/              # pure library: Execution/ (LoadProfile, LoadRunner, VirtualUser, RequestRateLimiter),
                                  #   Metrics/ (LatencyHistogram, MetricsRecorder), Safety/ (AddressGuard, GuardedConnect),
                                  #   Scenarios/ (ScenarioValidator),
                                  #   Analysis/ (RunAnalyzer, CapacityAnalyzer, RunComparison, ReportSentence)
  Breakpoint.Agent/               # Worker Service: AgentWorker (pull loop), RunExecutor, AgentStatus (heartbeat), ControlPlaneClient
  Slowshop.Api/                   # demo target
/web                              # React SPA (built into Breakpoint.Api/wwwroot)
/tests
  Breakpoint.Engine.Tests/        # histogram, aggregator, scheduler math, AddressGuard table tests, CapacityAnalyzer
  Breakpoint.Agent.Tests/         # executor vs TestTargetServer (accuracy, timeouts, cancellation, caps)
  Breakpoint.Api.IntegrationTests/ # auth, isolation, verification, run lifecycle, CI tokens, watchdog, ingestion idempotency
  Slowshop.Api.IntegrationTests/  # endpoints, regression parity (same data, only slower), verification file
/pipelines
  azure-pipelines.yml             # Build → Deploy → DeployAgent → PerfGate (one file; the gate is one script step)
/deploy/vm
  cloud-init.yaml  bootstrap.sh  breakpoint-agent.service  breakpoint-agent-guard.service  egress-guard.nft
  99-breakpoint-sysctl.conf  10-breakpoint-sshd.conf  99-breakpoint-journald.conf  deploy.sh  rollback.sh  test-deploy.sh
  (no limits.conf: PAM limits don't apply to systemd services; LimitNOFILE is in the unit)
/scripts
  perf-gate.sh  publish-agent.sh  sql/grant-managed-identity.sql  ops/create-alerts.sh
/docs
  runbooks/  kql/  slowshop-bottlenecks.md  load-model.md   (architecture diagram: README, Mermaid; ADRs: §22)
# /infra: Bicep mirroring the real resources (ADR-062). Phase B adds: /docs/postmortems (after the incident drill, §16.5)
```

---

## 7. Domain model & database

### 7.1 Entities (control plane DB `breakpoint`)

| Entity | Key fields | Notes |
|---|---|---|
| `AppUser` (Identity) | Id, Email, DisplayName | roles: Admin, User |
| `Project` | Id, OwnerId, Name, CreatedAt | owner isolation (global query filter by current user, Admin bypass explicit) |
| `Target` | Id, ProjectId, Origin, VerificationToken, VerificationMethod, VerifiedAt, VerificationExpiresAt, AppInsightsResourceId? (M5, F-14: ARM id of the target's App Insights component, ADR-040) | unique (ProjectId, Origin) |
| `Scenario` | Id, ProjectId, TargetId, Name, Definition (JSON column), Version (int), RowVersion, UpdatedAt | Definition = steps + stages + thresholds + timeout; `nvarchar(max)` + `CHECK (ISJSON(...) = 1)`; FK to Target is NO ACTION (second cascade path) → deleting a used target answers 409 |
| `Run` | Id, ProjectId, ScenarioId?, ScenarioName, TargetOrigin, ScenarioSnapshot (JSON), Status, CancelRequested, Trigger (Manual/CI), Label, StartedByUserId?, AgentId?, AssignAttempts, QueuedAt, AssignedAt?, StartedAt?, EndedAt?, LastMetricsAt?, PlannedDurationSeconds, PeakVirtualUsers, PeakArrivalsPerSecond? (open model only, ADR-051), FailureReason?, Error?, AgentSaturated, Verdict? (M4: set with the terminal status; `Inconclusive` for every end but `Completed`), IsBaseline (M5, F-13), HistogramsPurgedAt? (ADR-047), RowVersion | status changes only via `RunStateMachine` (the atomic claim `Queued → Assigned` is one SQL statement whose `WHERE Status = 'Queued'` makes it a legal transition by construction). Name + origin are copied so a run stays readable after its scenario is deleted: deleting a scenario sets `ScenarioId = NULL` on its runs (FK NO ACTION: a second cascade path Project → Scenario → Run is not allowed) |
| `RunSecond` | RunId, StepIndex (−1 = all steps), Second, Requests, Successes, HttpErrors, Timeouts, ConnectionErrors, BodyTooLarge, ExtractionErrors (ADR-050), ActiveVUs, P50Us, P95Us, P99Us, MaxUs, StatusCodes (JSON), Histogram (varbinary) | PK (RunId, StepIndex, Second) → idempotent upsert (delete + insert of the batch's seconds in one transaction); percentiles are computed by the server from the histogram, never taken from the agent |
| `RunSummary` | RunId (PK), ComputedAt, Summary (JSON: totals, status codes and percentiles overall and per step, error groups, threshold checks, 10 s windows, capacity analysis, sentence) | a cache of what the `RunSecond` rows say (ADR-035): written when the agent reports the end, computed on first read for runs ended another way (watchdog, restart), deleted when late metrics arrive for an ended run; permanent once the run's histograms were purged (ADR-047). Status-code counts live in this JSON (no `RunStatusCode` table) |
| `Agent` | Id, Name, Region, SecretHash, IsEnabled, CreatedAt, LastHeartbeatAt?, Version? | the current run is derived from `Run` (no second source of truth); live heartbeat data is kept in memory (ADR-034) |
| `CiToken` | Id, ProjectId, Name, Prefix, SecretHash, CreatedAt, LastUsedAt?, RevokedAt? | token `bp_<prefix>_<secret>`: prefix = 12 hex chars (unique index, the lookup key), SHA-256 of the whole token stored; revoking keeps the row (list + audit). At most 20 active tokens per project (ADR-037) |
| `ShareLink` (SHOULD) | Id, RunId, TokenHash (SHA-256, unique), CreatedAt, RevokedAt? | at most one active link per run (filtered unique index `RevokedAt IS NULL`); cascade from Run (ADR-041, ADR-058) |
| `AuditEntry` | Id, At, UserId?, Action, EntityType, EntityId, Details (JSON) | append-only |
| `PlatformSetting` | Key, Value | e.g. `KillSwitch=true` |

### 7.2 Database rules
- All tables use `datetimeoffset` (UTC) for times; latencies stored as **microseconds** (`int`/`bigint`) — never floating milliseconds.
- `Run`, `Scenario` have `rowversion` concurrency tokens; conflicts → 409 ProblemDetails.
- Indexes: `Run (ProjectId, QueuedAt DESC)`, `Run (Status) INCLUDE (AgentId)` for queue polling, `RunSecond` clustered PK as above, `Target (ProjectId, Origin)` unique, `CiToken (Prefix)` unique.
- **Storage budget:** a 10-minute run with 10 steps = 6 600 `RunSecond` rows; histograms ~0.2–2 KB each → ≤ ~15 MB/run worst case, typically far less. Per-second **histograms** older than 30 days are emptied after a run ends (percentiles + summary stay, ADR-047). Free tier = 32 GB → no risk at portfolio scale.
- **Free SQL compute:** writes happen only during runs, so the DB can auto-pause between runs. Do not add pollers that keep the DB awake 24/7 (watchdog only queries when non-terminal runs exist — it checks an in-memory flag set at run start/after restart).

### 7.3 Migrations policy
- Code-first migrations in `Breakpoint.Api/Data/Migrations`; reviewed SQL (`dotnet ef migrations script`) attached to the PR for every migration.
- Production: EF **migration bundle** executed by the pipeline before deploying the app (ADR-005). Never `Database.Migrate()` at startup in Production.
- Slowshop has its own small migrations + a seed (10 000 products, 50 categories) — seeding via an idempotent admin endpoint protected by a key, or a migration-time seed.

---

## 8. API design

### 8.1 Conventions
- JSON, camelCase, ProblemDetails for errors (`type`, `title`, `status`, `detail`, `errors`), no stack traces in Production.
- IDs are GUIDs (v7 if available in .NET 10 — `Guid.CreateVersion7()`) to keep inserts index-friendly.
- Pagination: `?page=&pageSize=` (max 100) for lists.
- Time values in ISO 8601 UTC; latency values in **ms with 1 decimal** in public DTOs, µs internally.
- OpenAPI document generated and committed as `web/openapi/openapi.json` (a test compares it with the API; `UPDATE_OPENAPI=1` rewrites it); SPA types generated from it with `openapi-typescript` (ADR-060). [T]

### 8.2 Endpoints

**UI API (cookie auth + antiforgery)**
```
GET    /api/auth/antiforgery                      (sets the readable XSRF-TOKEN cookie; SPA echoes it in X-XSRF-TOKEN)
POST   /api/auth/login | /api/auth/logout        GET /api/auth/me
GET    /api/auth/register → { enabled }           POST /api/auth/register   POST /api/auth/register/complete   (F-22; 404 while closed)
GET    /api/auth/password-reset → { byEmail }     POST /api/auth/password-reset (404 without email)   POST /api/auth/password-reset/complete   (ADR-064)
GET    /api/projects                              POST /api/projects       GET/PUT/DELETE /api/projects/{id}
GET    /api/projects/{id}/targets                 POST /api/projects/{id}/targets
GET    /api/targets/{id}                          POST /api/targets/{id}/verify   DELETE /api/targets/{id} (409 if scenarios use it)
PUT    /api/targets/{id}/app-insights { resourceId }   (SHOULD, F-14: null/empty clears it)
GET    /api/projects/{id}/scenarios               POST /api/projects/{id}/scenarios
GET    /api/scenarios/{id}                        PUT /api/scenarios/{id}  DELETE /api/scenarios/{id}
POST   /api/scenarios/{id}/runs                   (start run)
GET    /api/projects/{id}/runs?page=
GET    /api/scenarios/{id}/trend                 (F-21: key numbers of its last 50 completed runs, oldest first)
GET    /api/runs/{id}                             (status + verdict)
GET    /api/runs/{id}/report                      (summary, threshold checks, capacity, per-step and error tables; 409 while the run is active)
GET    /api/runs/{id}/series?stepIndex=-1         (per-second points for charts)
GET    /api/runs/{id}/scenario                    (the scenario as it ran: the snapshot, not the current version)
POST   /api/runs/{id}/cancel                      POST /api/runs/{id}/baseline   (mark as its scenario's baseline)
GET    /api/runs/{id}/baseline                    (the baseline of this run's scenario; 404 if none)
GET    /api/runs/{id}/compare/{otherId}           (SHOULD: {id} = baseline side, {otherId} = the run compared with it)
GET    /api/runs/{id}/telemetry                   (SHOULD, F-14: { url } of the target's App Insights for the run's window; url null if not configured or the run never started)
POST   /api/runs/{id}/share → 201 { token, url, createdAt } (shown once; replaces an active link; also while the run is active; 409 if two are made at once)
GET    /api/runs/{id}/share → { createdAt } | 404 if none   DELETE /api/runs/{id}/share → 204 (idempotent)   (SHOULD, F-15)
GET    /api/projects/{id}/ci-tokens               POST .../ci-tokens   DELETE /api/ci-tokens/{id}
```
**Admin**
```
GET/POST /api/admin/users GET /api/admin/projects (read-only, FR-02 AC3)   POST /api/admin/users/{id}/disable|enable
POST /api/admin/users/{id}/password-reset-link → { token, expiresAt } (shown once; 409 while disabled)
GET/POST /api/admin/agents     POST /api/admin/agents/{id}/rotate|disable
POST /api/admin/kill-switch { enabled }                   GET /api/admin/audit?page=
```
**CI API (Bearer CI token)**
```
POST /api/ci/runs { scenarioId, label }  →  202 { runId, status, plannedDurationSeconds, statusUrl, reportUrl }
GET  /api/ci/runs/{id}                   →  { runId, status, verdict, plannedDurationSeconds, failureReason, error, summary, reportUrl, baseline }   (?maxP95RegressionPercent=N fills baseline, FR-09 AC3)
                                            (summary only once the run ended: sentence, totals, p95/p99, error rate, threshold checks)
POST /api/ci/runs/{id}/cancel            →  202 (same shape) | 409 if it already ended
                                            (perf-gate.sh cancels its run when it times out or the pipeline is cancelled: no load without a watcher)
All three answer the same JSON shape.
```
A CI token acts as the project's owner, narrowed to its one project (ADR-037): the scenario and run must belong to that project (404 otherwise), the run counts against the owner's daily quota, the audit entry names the token. Rate limit per token. CI endpoints accept only this scheme; the token is refused everywhere else.
**Agent API (Authorization: Agent <id>.<secret>)**
```
POST /api/agent/heartbeat { version, cpuPercent, memoryMb, openSockets }
POST /api/agent/jobs/next             → 200 { runId, scenarioSnapshot, caps } | 204 (long-poll up to 20 s)
POST /api/agent/runs/{id}/started
POST /api/agent/runs/{id}/metrics { sequence, seconds: [...] }  → { continue: bool }   (false = stop)
POST /api/agent/runs/{id}/finished { reason: Completed|Cancelled|Failed, error? }
```
**Hub:** `/hubs/runs` (cookie auth) — `JoinRun(runId)` / `LeaveRun(runId)` (ownership check; no share tokens, ADR-058), server events `RunPoint` (whole-run point + per-step rps/p95 of one second) and `RunStatusChanged` (the run DTO). A client joins first, then loads the history over REST and merges by second, so no point falls between the two (ADR-036).
**Public:** `GET /r/{shareToken}` (SPA route + `GET /api/shared/{shareToken}`: anonymous, rate-limited per IP, `Cache-Control: no-store`, the same 404 for unknown, malformed and revoked tokens), `GET /health/live`, `GET /health/ready`.

---

## 9. Load engine design (`Breakpoint.Engine`)

### 9.1 Execution model (closed)
- **Virtual user (VU)** = an async loop: for each step → build request → send → read body → classify → record → `Task.Delay(thinkTime)`; repeat until stopped.
- **Scheduler** ticks every 100 ms, computes the target VU count from the stages (linear interpolation) and starts/stops VUs to match. Stopping = set a per-VU stop flag (finish current iteration, max 5 s), then cancel. At the planned end of the run all VUs are cancelled at once (in-flight requests are excluded), so no data lands after the planned duration.
- **Rate cap** (`RequestRateLimiter`): token bucket without burst (GCRA): every request reserves the next slot, slots are 1/cap apart, so no 1-second window holds more than cap + 1 requests, even right after an idle phase.
- **Little's law** to explain results: `throughput (rps) ≈ VUs / (response time + think time)`. When response time grows, throughput of a closed model **automatically drops** — that is why a plateau in rps while VUs grow means saturation.
- **Coordinated omission (known limitation):** in a closed model a slow response delays the next request of that VU, so the load generator "politely waits" and under-reports the latency users would experience at a fixed arrival rate. Documented in the report footer and `docs/load-model.md`; fixed by the open model (F-19: constant arrival rate, requests scheduled by time, latency measured from the *intended* send time).

### 9.1a Execution model (open, F-19)
- **Arrival times** come from the stages: the planned rate is integrated, and user *n* arrives when the integral reaches *n* − 0.5. So arrivals are evenly spaced at a constant rate and follow a ramp exactly (`LoadProfile.ArrivalTimes`).
- **Dispatcher:** one loop waits for the next arrival and gives it to a free virtual user (reused, at most `maxVirtualUsers`). When none is free it waits, so later arrivals become late too.
- **Coordinated omission is corrected:** while the dispatcher is behind, the first request of an arrival is timed from the planned arrival, not from the send. If a user was free, latency runs from the send, so the agent's own timer (about 1 ms) is not blamed on the target. Later steps are always timed from their send: their intended time is "after the previous answer".
- **Caps:** peak arrivals/s × steps ≤ the requests/s cap, so the rate limiter never has to hold a planned request back for long; and arrivals/s × total think time between steps < `maxVirtualUsers` (Little's law), or the plan could not be kept even by an instant target. The validator refuses anything else.
- The virtual users of a second are then the users **in progress**: a measurement that grows when the target slows down.

### 9.2 HTTP client setup and why
- One `SocketsHttpHandler` per run (not per request → avoids socket exhaustion; not global → each run starts with fresh connections).
- `MaxConnectionsPerServer = maxVUs`, `PooledConnectionLifetime = 2 min` (respects DNS changes), `EnableMultipleHttp2Connections = true`, HTTP/1.1 by default.
- [T] **HTTP/2** (`http2` of the scenario, ADR-059) is negotiated during the TLS handshake. If the target answers over HTTP/1.1 instead, the run stops as `Failed` and says so. Virtual users then share connections (up to the target's limit of parallel requests on each, usually 100), as many tabs of one browser would, so a run opens far fewer connections than users.
- `ConnectCallback`: resolve DNS → run `AddressGuard` on **every** resolved address → connect only to allowed IPs → `NoDelay = true`.
- `AllowAutoRedirect = false`, `UseCookies = false`, `AutomaticDecompression = All`, `ResponseDrainTimeout` small.
- Per-request `CancellationTokenSource` linked to the run token with the scenario timeout.

### 9.3 Measurement
- Timestamps via `Stopwatch.GetTimestamp()`, converted to µs.
- Recording into a per-second, per-step histogram **without locks on the hot path** (`MetricsRecorder`): VUs record with atomic increments into the active interval; once per second the flusher swaps in a second (reused) interval and waits, with a writer/reader phaser, until no writer is still inside the old one. No count is lost or lands in an already-sent second, and no grace period is needed.
- A request belongs to the second in which it **completed**. Seconds are numbered from the run start (0-based); every second reports every step (zero rows included), so charts have no gaps.
- The latency histogram holds every request that got an answer **or timed out** (a timeout is what the user waited); connection errors are counted but not in the histogram (a refused connect takes microseconds and would flatter p50). Cancelled requests are excluded everywhere.

### 9.4 Agent self-protection
- Rate limiter (token bucket) at the cap rps across all VUs.
- If agent CPU > 85 % for 5 s → mark run summary "agent saturated — results unreliable" (do not silently produce wrong numbers).
- OS limits: `LimitNOFILE=65535` in the systemd unit; ephemeral port range widened (§14).

---

## 10. Metrics pipeline (agent → control plane → browser)

1. Agent posts batch `{ sequence, seconds: [{ second, stepIndex, counts..., histogramBase64 }] }` every ~1 s (gzip request body).
2. Control plane validates agent ↔ run assignment, **upserts** `RunSecond` rows by PK (idempotent: retries with the same sequence/second overwrite identical data).
3. Computes whole-run point for that second (merging step histograms) and broadcasts `RunPoint` to SignalR group `run:{id}`.
4. Response `{ continue: !CancelRequested && !KillSwitch }` — cancellation needs no extra channel.
5. On `finished`: status terminal + verdict, merge all histograms per step and overall → `RunSummary` + capacity analysis (§11) in the same transaction → broadcast `RunStatusChanged` (every status change is broadcast from one place, a `SaveChanges` interceptor; ADR-036). Runs ended otherwise (watchdog, agent restart, cancel before start) get their summary on first read (ADR-035).

**Why histograms and not averages:** percentiles cannot be averaged (avg of per-second p95 ≠ p95 of the run). Merging histograms gives the exact p95 for any window (whole run, one stage, one step).

---

## 11. Thresholds & capacity analysis (`CapacityAnalyzer`)

- **Windows:** 10-second windows over the run (merged histograms per window), aligned to second 0. A window with fewer than 5 s of data is dropped (too few seconds to judge): in practice the trailing one, or one cut short by a gap in the metrics; a window with neither virtual users nor requests is skipped.
- **Window OK** if p95 (and p99 if set) ≤ threshold and error rate ≤ threshold (errors = HTTP errors + timeouts + connection errors + extraction errors). A window with virtual users but no completed request is not OK (everything hung). Without thresholds there is no OK/not-OK, so no capacity point (the report states the peak load instead).
- **Capacity point** = the highest average-VU window that was OK **before** the first sequence of ≥ 2 consecutive not-OK windows. Report: VUs, rps and p95 at that point; plus the first breaching window ("at ~X VUs p95 reached Y ms").
- **Saturation hint:** over the ramp, if VUs increased by ≥ 30 % across windows while rps increased by < 5 % → "throughput plateaued at ~Z rps — the target (or one of its dependencies) is saturated". Precisely: the earliest window *i* for which a later window *j* has ≥ 1.3 × the VUs of *i* while every window in (*i*, *j*] has at least the VUs of *i* and < 1.05 × the rps of *i*. A plateau at ≥ 95 % of the rate cap is reported as "reached the platform's rate cap" instead (the limit is ours, not the target's).
- **Verdict** (whole run): Passed if overall thresholds hold; Failed otherwise; Inconclusive if cancelled/failed/agent saturated.
- Sentence template: *"Slowshop handled up to ~180 virtual users (~240 req/s) with p95 under 500 ms. Above that, p95 rose to 1.9 s and 3 % of requests failed (HTTP 503). Throughput plateaued at ~250 req/s."*
- **Open model (ADR-051):** the load of a window is its planned arrival rate instead of its average VUs, everywhere above (capacity point, plateau, sentence: "~40 new users/s"). The report also says how many of the planned users were served when more than 5 % were not.
- This is a **heuristic**, stated as such in the UI ("estimate based on 10-second windows"). Unit tests with synthetic series cover: clean pass, early breach, single spike (must not count), plateau detection.

---

## 12. Frontend design

### 12.1 Pages / routes
| Route | Content |
|---|---|
| `/login` | login form |
| `/` | projects list |
| `/projects/:id` | tabs: Targets · Scenarios · Runs · CI tokens |
| `/targets/:id` | verification instructions (file path + content, copy buttons), "Verify now", status/expiry |
| `/scenarios/:id` | editor: steps (add/reorder/remove), stages with **load-profile preview chart**, thresholds, timeout; "Start run" |
| `/runs/:id` | **live view** while running (3 charts + status + Stop) → **report** when finished (verdict banner, capacity sentence, charts with markers, per-step table, errors table, "Mark as baseline", "Compare", "Share", "Open target telemetry") |
| `/runs/:a/compare/:b` | side-by-side metrics with deltas (SHOULD) |
| `/r/:token` | shared read-only run: live numbers while active, then the report (SHOULD) |
| `/admin/agents`, `/admin/users`, `/admin/audit` | admin pages; kill switch toggle in header for Admin |

### 12.2 Principles
- The **report is the product**: the first thing on the page is one sentence a manager understands; numbers and charts follow.
- Server is the source of truth; TanStack Query for REST; SignalR only appends points to the cached series.
- All forms validated client-side with Zod **and** server-side (server wins).
- Charts: threshold lines, capacity-point marker, consistent colors for p50/p95/p99; "Show numbers" table for accessibility.
- No secrets rendered in shared views.
- **Visual language (ADR-044):** cool "chart paper" neutrals with one signal colour (orange) kept for the breakpoint itself: brand mark, p95 limit, breach marker, focus ring, the active tab, and the one action that sends load ("Start run"). Other primary buttons are ink. Pass/fail/warn colours only for verdicts and for live numbers over a scenario's own threshold. Archivo's width axis makes headings and key numbers wide, body text normal; monospace only for URLs, paths and tokens. Semantic colour tokens (CSS variables) with a dark theme that follows the system.
- **Motion answers actions:** page and tab transitions, press/hover/focus states, the report's verdict reveal; nothing moves on its own except live data and the live indicator. `prefers-reduced-motion` turns transitions off.

---

## 13. Azure infrastructure

### 13.1 Resource overview
Everything lives in one resource group in **Sweden Central**. Several resource names carry the legacy prefix `coursesmith` — Azure resources cannot be renamed and these names are internal only (ADR-025). Public names (web app URLs) use `breakpoint` / `slowshop`. Full real state with IDs: §13.6.

| Role | Resource | Notes |
|---|---|---|
| Resource group | `rg-coursesmith-prod` | everything; deleting it deletes all |
| Control plane hosting | plan `asp-coursesmith-prod` (Linux B1) → Web App **`app-breakpoint-pv7002`** | MI, https-only, TLS 1.2, FTPS off, WebSockets on, Always On, HTTP/2 |
| Demo target hosting | plan **`asp-slowshop-prod`** (Linux B1) → Web App **`app-slowshop-pv7002`** | separate plan so load never hits the control plane (ADR-024) |
| Databases | SQL server `sql-coursesmith-pv7002` → DBs **`breakpoint`**, **`slowshop`** | free offer, serverless, AutoPause, Entra-only auth |
| Blob storage | `stcoursesmithpv7002` → container **`dataprotection`** | `reports` container in Phase B |
| Secrets | Key Vault `kv-coursesmith-pv7002` | RBAC mode |
| Telemetry | Log Analytics `log-coursesmith-prod` (0.1 GB/day cap) → App Insights `appi-coursesmith-prod` (**platform**) and **`appi-slowshop-prod`** (**target**) | separate so platform and target telemetry don't mix |
| Load agent | VM **`vm-bp-agent-01`** | §13.6, §14 |
| Alerts | action group `ag-breakpoint` | to create (§13.7, §16.3) |

### 13.2 Identity & secrets
- Control plane → SQL/Blob/Key Vault: system-assigned managed identity, `DefaultAzureCredential`; contained DB users created by `scripts/sql/grant-managed-identity.sql`.
- Slowshop → its own DB via its own managed identity.
- Agent → control plane: agent key (stored in `/etc/breakpoint-agent/agent.env`, `root:bpagent 0640`). **No managed identity on the VM** (ADR-025).
- CI → control plane: CI token in an Azure DevOps **secret variable**.
- Data Protection keys persisted to Blob (`dataprotection` container), optionally wrapped with a Key Vault key — otherwise auth cookies break after restart/scale-out.
- Locally: `dotnet user-secrets`, SQL Server container, Azurite; no secrets in `appsettings.Development.json`.

### 13.3 Bicep
Resources were created manually (ADR-018); `infra/main.bicep` with `modules/{data,web,agent,monitoring}.bicep` mirrors them (ADR-062). `scripts/ops/infra-what-if.sh` compares the two and changes nothing. Personal values (SQL admin, IP address, SSH key, alert email) come from the environment or from the live resources, never from the repository.

Result on 2026-12-29: no difference in any setting. `what-if` still lists 7 resources as "modify"; all of it is known noise: read-only defaults of the network card and the shutdown schedule, `siteConfig.netFrameworkVersion`/`localMySqlEnabled`, and three role assignments whose `principalId` it can't evaluate. Anything else in the output is drift.

Not in Bicep: app settings (§13.4; Bicep would replace the whole set), Key Vault secret values, database users. **Nothing has been deployed from these files**; the pipeline only checks that they compile.

### 13.4 App configuration (control plane app settings)
```
ASPNETCORE_ENVIRONMENT=Production
APPLICATIONINSIGHTS_CONNECTION_STRING=<appi-coursesmith-prod>
ConnectionStrings__Default=Server=tcp:sql-coursesmith-pv7002.database.windows.net,1433;Database=breakpoint;Authentication=Active Directory Default;Encrypt=True
KeyVault__Uri=https://kv-coursesmith-pv7002.vault.azure.net/
Storage__AccountName=stcoursesmithpv7002
DataProtection__Container=dataprotection
Safety__MaxVirtualUsers=200
Safety__MaxRequestsPerSecond=300
Safety__MaxDurationSeconds=600
Safety__MaxRunsPerUserPerDay=20
Registration__Enabled=false            # true needs the email settings (ADR-054)
Email__SmtpHost=…  Email__From=…       # optional (ADR-064); any provider's submission endpoint, port 587 + STARTTLS
Email__PublicUrl=https://<this site>   # needed with SmtpHost: where the links in the messages point
Email__User=…      Email__Password=@Microsoft.KeyVault(...)
Agents__HeartbeatTimeoutSeconds=30
```
Bootstrap of the first Admin (closed registration, ADR-027): `Bootstrap__AdminEmail` + `Bootstrap__AdminPassword` (Key Vault reference) — created at startup if missing; remove the password setting after the first login. Development only: `DevSeed__Password` (user-secrets) seeds `admin@`/`user@breakpoint.local` + a demo project with the local Slowshop as a pre-verified target.
`Targets__AllowHttp` / `Targets__AllowLoopback` / `Targets__AllowedPorts` exist for local development and tests; the API **refuses to start** with them outside Development/Testing.
Slowshop: `ConnectionStrings__Default` (DB `slowshop`), `APPLICATIONINSIGHTS_CONNECTION_STRING=<appi-slowshop-prod>`, `Verification__Token=@Microsoft.KeyVault(...)`, `Demo__Regression=false`.
Options classes with `ValidateDataAnnotations().ValidateOnStart()` — fail fast on missing config.

### 13.5 Cost control
- **Azure Free Trial: $200 for 30 days (created 2026-12-08, ends ~2027-01-07), spending limit ON** (ADR-014). Nothing is charged beyond the credit; services are disabled after the trial unless upgraded.
- Monthly run-rate (Sweden Central, retail prices checked 2026-12-09 via the Azure Retail Prices API): 2× B1 plans ≈ $26; VM `Standard_B2ats_v2` $0.00972/h ≈ **$7** if running 24/7 (+ Standard public IP ≈ $3–4, 30 GB StandardSSD ≈ $2–3); SQL free; storage/logs ≈ $1–3 → **≈ $40/month**, well inside the trial credit. Since 2026-12-29 the VM is `Standard_D2ls_v5` (ADR-048): ≈ $66 if running 24/7, so ≈ **$100/month**, less with the nightly shutdown.
- VM: **auto-shutdown at 23:00 UTC (01:00 Helsinki)** is configured; start it before working (`az vm start -g rg-coursesmith-prod -n vm-bp-agent-01`); deallocate when idle for days. (Extension E6: control plane starts/stops the VM on demand.)
- If 1 GB RAM turns out too small for the agent: resize to `Standard_B2als_v2` (2 vCPU / 4 GB, $0.0389/h ≈ $28/month) — one command, VM restarts (ADR-028).
- Log Analytics cap 0.1 GB/day; Slowshop telemetry sampling on during load tests (load tests generate a lot of request telemetry — set `SamplingRatio` explicitly, document it).
- Budget alert $25/$50 in Cost Management once available (new subscriptions can take up to ~48 h).
- **Decided 2026-12-29 (ADR-049): no upgrade to pay-as-you-go now.** Before ~2027-01-07: finish the work, take screenshots, record a video, rebuild the README around them, write a LinkedIn post. The project is brought back when there is a need for it.

### 13.6 Provisioned state (REAL — created 2026-12-08/09 via Azure CLI in Cloud Shell + portal)

**Subscription / tenant**
- Subscription "Azure subscription 1", id `1740ef91-54b4-4843-af3e-1fa62d35e900`; offer *Free Trial*, my role Owner, **spending limit ON**. Trial deadline **~2027-01-07**.
- Directory `pavlovus7002gmail.onmicrosoft.com`; account `pavlovus7002@gmail.com` (personal Microsoft account).
- Registered resource providers include Microsoft.Web, Sql, Insights, Compute, Network, DevTestLab (auto-shutdown).

**Resources** (region Sweden Central, ADR-015; new ones tagged `project=breakpoint`)

| Resource | Real name / value | Details |
|---|---|---|
| Resource group | `rg-coursesmith-prod` | |
| SQL server | `sql-coursesmith-pv7002.database.windows.net` | **Entra-only auth**; Entra admin = my account (OID `55f31f9f-0735-4cc1-8f56-6ef19190e3f7`) |
| SQL DB | `breakpoint` | `GP_S_Gen5`, 2 max vCores, min 0.5, **free offer**, exhaustion = **AutoPause**, backup redundancy Local. Never choose "Continue for additional charges" (irreversible) |
| SQL DB | `slowshop` | same settings as `breakpoint` |
| SQL firewall | `AllowAzureServices` (0.0.0.0); **`AllowPavloLaptop` = 88.148.151.79** | update the laptop rule when my public IP changes (`az sql server firewall-rule update ... -n AllowPavloLaptop`) |
| App Service plan | `asp-coursesmith-prod` | Linux B1 — control plane only |
| Web App | **`app-breakpoint-pv7002.azurewebsites.net`** | `DOTNETCORE:10.0`, https-only, FTPS disabled, min TLS 1.2, HTTP/2, **WebSockets on**, Always On; system MI principalId **`a1bca2ce-fbdc-4e75-bfeb-08ad9100db47`**; health check path **`/health/live`** (ADR-031) |
| App Service plan | `asp-slowshop-prod` | Linux B1 — Slowshop only |
| Web App | **`app-slowshop-pv7002.azurewebsites.net`** | same hardening (no WebSockets needed); system MI principalId **`d4277b72-c667-43d4-81b1-bd73942f5d3d`**; health check path **`/health/live`** |
| Key Vault | `kv-coursesmith-pv7002` (`https://kv-coursesmith-pv7002.vault.azure.net/`) | RBAC; secrets `bootstrap-admin-password` (no longer referenced, kept to restore the admin), `slowshop-verification-token` |
| Storage | `stcoursesmithpv7002` | Standard_LRS, private; container **`dataprotection`** |
| Log Analytics | `log-coursesmith-prod` | cap 0.1 GB/day, 30 days |
| App Insights | `appi-coursesmith-prod` → platform (`app-breakpoint`); `appi-slowshop-prod` → Slowshop | both workspace-based on `log-coursesmith-prod` |
| VM | **`vm-bp-agent-01`**, public IP **`57.174.224.32`** | Ubuntu 24.04 LTS (`Ubuntu2404`), **`Standard_D2ls_v5` (2 vCPU, 4 GB RAM, not burstable; since 2026-12-29, ADR-048; created as `Standard_B2ats_v2`)**, 30 GB StandardSSD, admin user `azureuser`, **SSH key only** (my `~/.ssh/id_ed25519`), **no managed identity**, auto-shutdown 23:00 UTC |
| NSG | `vm-bp-agent-01NSG` | only inbound rule: `AllowSSHFromPavlo` TCP 22 from **88.148.151.79/32** (update when my IP changes); everything else denied by default |
| Network | `vm-bp-agent-01VNET`, `vm-bp-agent-01VMNic`, `vm-bp-agent-01PublicIP` (Standard) | created by `az vm create` |

**Role assignments (RBAC)**
- `app-breakpoint-pv7002` MI → *Key Vault Secrets User* (Key Vault), *Storage Blob Data Contributor* (storage account).
- `app-slowshop-pv7002` MI → *Key Vault Secrets User* (Key Vault).
- Me → *Key Vault Secrets Officer*, *Storage Blob Data Contributor*.
- Azure DevOps service connection identity (`pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4`, object id `bc84f77d-9724-4516-9986-e3ca80729b38`) → *Contributor* on `rg-coursesmith-prod`.

**Database users (contained, Entra)** — created via portal Query editor
| DB | User | Roles |
|---|---|---|
| `breakpoint` | `app-breakpoint-pv7002` (web app MI) | `db_datareader`, `db_datawriter` |
| `slowshop` | `app-slowshop-pv7002` (web app MI) | `db_datareader`, `db_datawriter` |
| both | `pavlovus7002-pavlovus7002-12bb5a2d-…e10a4` (Azure DevOps pipeline identity) | `db_ddladmin`, `db_datareader`, `db_datawriter` — runs EF migration bundles (§15.3) |

T-SQL used (keep in `scripts/sql/grant-managed-identity.sql`):
```sql
CREATE USER [app-breakpoint-pv7002] FROM EXTERNAL PROVIDER WITH OBJECT_ID = 'a1bca2ce-fbdc-4e75-bfeb-08ad9100db47';
ALTER ROLE db_datareader ADD MEMBER [app-breakpoint-pv7002];
ALTER ROLE db_datawriter ADD MEMBER [app-breakpoint-pv7002];
-- slowshop DB: same with [app-slowshop-pv7002], OBJECT_ID 'd4277b72-c667-43d4-81b1-bd73942f5d3d'
-- pipeline identity: the user name MUST equal the service principal display name
CREATE USER [pavlovus7002-pavlovus7002-12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4] FROM EXTERNAL PROVIDER WITH OBJECT_ID = 'bc84f77d-9724-4516-9986-e3ca80729b38';
ALTER ROLE db_ddladmin ADD MEMBER [...]; ALTER ROLE db_datareader ADD MEMBER [...]; ALTER ROLE db_datawriter ADD MEMBER [...];
```

**App settings already set**
- `app-breakpoint-pv7002`: everything listed in §13.4 (`ConnectionStrings__Default` → DB `breakpoint`, App Insights = `appi-coursesmith-prod`) + `Bootstrap__AdminEmail`. `Bootstrap__AdminPassword` (Key Vault reference) was removed after the first admin login (2026-12-12).
- `app-slowshop-pv7002`: `ASPNETCORE_ENVIRONMENT=Production`, `APPLICATIONINSIGHTS_CONNECTION_STRING` (= `appi-slowshop-prod`), `ConnectionStrings__Default` → DB `slowshop` (same format), `KeyVault__Uri`, `Demo__Regression=false`, `Verification__Token=@Microsoft.KeyVault(SecretUri=.../secrets/slowshop-verification-token/)` (token of the production Slowshop target).

**Azure DevOps**
- Organization `https://dev.azure.com/pavlovus7002`, private project `pavlovus7002`.
- Service connection **`azure-coursesmith-prod`**: ARM, **workload identity federation**, scoped to `rg-coursesmith-prod`, id `12bb5a2d-32a6-4fbf-a60f-d3d1912e10a4`; not authorized for all pipelines (first run asks for approval).
- Parallel jobs: Microsoft-hosted **1 job / 1800 min per month**, self-hosted 1 job — **verified by the first pipeline run (2026-12-12).**
- Pipeline created from `pipelines/azure-pipelines.yml` (GitHub app, repo `pavlovus/breakpoint`); service connection and environment `production` permitted for it on the first run.

**Shape of the commands used** (for Bicep translation later)
```bash
az sql db create -g $RG -s $SQL -n breakpoint --edition GeneralPurpose --compute-model Serverless --family Gen5 \
  --capacity 2 --min-capacity 0.5 --use-free-limit --free-limit-exhaustion-behavior AutoPause --backup-storage-redundancy Local
az webapp create -g $RG -p asp-coursesmith-prod -n app-breakpoint-pv7002 --runtime 'DOTNETCORE:10.0' --https-only true --assign-identity '[system]'
az webapp config set -g $RG -n app-breakpoint-pv7002 --web-sockets-enabled true --always-on true --ftps-state Disabled --min-tls-version 1.2 --http20-enabled true
az appservice plan create -g $RG -n asp-slowshop-prod --is-linux --sku B1
az monitor app-insights component create --app appi-slowshop-prod -g $RG -l swedencentral --workspace <log-analytics-id>
az vm create -g $RG -n vm-bp-agent-01 --image Ubuntu2404 --size Standard_B2ats_v2 --admin-username azureuser \
  --ssh-key-values '<my id_ed25519.pub>' --public-ip-sku Standard --nsg-rule NONE --os-disk-size-gb 30 --storage-sku StandardSSD_LRS
az network nsg rule create ... -n AllowSSHFromPavlo --priority 100 --source-address-prefixes <my-ip>/32 --destination-port-ranges 22
az vm auto-shutdown -g $RG -n vm-bp-agent-01 --time 2300
az role assignment create --assignee-object-id <mi> --assignee-principal-type ServicePrincipal --role 'Key Vault Secrets User' --scope <kv-id>
```

### 13.7 Remaining infrastructure tasks
- [x] **M1:** set App Service health check path **`/health/live`** on both web apps **after** the first deployment (ADR-031: probing `/health/ready` every minute would keep the free serverless DBs awake 24/7): `az webapp config set -g rg-coursesmith-prod -n <app> --generic-configurations '{"healthCheckPath": "/health/live"}'` (2026-12-12).
- [x] **M1:** Slowshop `Verification__Token` — after creating the Slowshop target in Breakpoint, store the generated token as Key Vault secret `slowshop-verification-token` and reference it: `Verification__Token=@Microsoft.KeyVault(SecretUri=...)` (2026-12-12).
- [x] **M3:** VM bootstrap (cloud-init / runbook §14.2): .NET 10 runtime, `bpagent` user, systemd unit, sysctl/limits, ufw, nftables IMDS block, **2 GB swap (important with 1 GB RAM)** — applied with `deploy/vm/bootstrap.sh` (2026-12-12).
- [x] **M5:** Azure DevOps Environment `agents` with the VM registered as a resource; Environment `production` with approval (2026-12-14).
- [x] **M5:** action group `ag-breakpoint` + alerts (§16.3): created with `scripts/ops/create-alerts.sh` (`ALERT_EMAIL` from the environment), action group tested from the portal (2026-12-14).
- [ ] Budget alert ($25/$50) when Cost Management becomes available.
- [x] Phase B: Bicep mirroring §13.6 (2026-12-29, §13.3).
- [ ] Phase B: create the separate migration principal (`docs/runbooks/migration-identity.md`).

---

## 14. Linux VM — load agent

### 14.1 Purpose
The VM is the **load generator**. Linux work here is real: a long-running network-heavy service, OS limits, firewall, deployment with rollback, troubleshooting under load.

### 14.2 Setup (scripted in `deploy/vm/cloud-init.yaml` + `docs/runbooks/vm-setup.md`)
1. Ubuntu 24.04 LTS; SSH keys only (`PasswordAuthentication no`, `PermitRootLogin no`); NSG + `ufw default deny incoming; ufw allow from <my-ip> to any port 22; ufw enable`.
2. `unattended-upgrades` (security), `fail2ban` (sshd), timezone UTC, `chrony` time sync (timestamps matter).
3. .NET 10 runtime: **`dotnet-runtime-10.0` from Ubuntu's own archive** (`noble-updates`/`noble-security`, verified 2026-12-12: 10.0.15) — no extra feed, patched by `unattended-upgrades` with the OS. Base runtime only: the agent is a worker, not a web app. The agent ships framework-dependent and portable (no RID), so a build on the arm64 laptop runs on the x64 VM.
4. Service user `bpagent` (no shell, no sudo). Layout:
   ```
   /opt/breakpoint-agent/releases/<buildId>/
   /opt/breakpoint-agent/current -> releases/<buildId>     # atomic symlink switch
   /etc/breakpoint-agent/agent.env                         # root:bpagent 0640 — Agent__ControlPlaneUrl, Agent__Id, Agent__Secret, optional APPLICATIONINSIGHTS_CONNECTION_STRING
   ```
5. systemd unit `breakpoint-agent.service`: `ExecStart=/usr/bin/dotnet /opt/breakpoint-agent/current/Breakpoint.Agent.dll`, `User=bpagent`, `EnvironmentFile=...`, `Restart=always`, `RestartSec=5`, **`LimitNOFILE=65535`**, hardening `NoNewPrivileges=true`, `ProtectSystem=strict`, `ProtectHome=true`, `PrivateTmp=true`, `CapabilityBoundingSet=` (empty), `Type=notify` with `UseSystemd()`; `TimeoutStopSec=60` (> the agent's 45 s shutdown that delivers a running test's last metrics); `RuntimeDirectory=breakpoint-agent` holds the state file (`Agent__StateFilePath=/run/breakpoint-agent/state`).
6. **Network tuning** (`/etc/sysctl.d/99-breakpoint.conf`): `net.ipv4.ip_local_port_range = 10240 65535`, `net.ipv4.tcp_tw_reuse = 1`, `net.core.somaxconn = 4096` (+ `vm.swappiness = 10`). Each change explained in `docs/runbooks/vm-setup.md` (why ephemeral ports and TIME_WAIT matter for a load generator).
7. **Defense in depth for IMDS:** `nftables` rule dropping outbound traffic from uid `bpagent` to `169.254.169.254` and `168.63.129.16` (the app-level guard is the primary control; this is the second layer). In its own table `inet breakpoint_agent_guard`, loaded by `breakpoint-agent-guard.service` which the agent unit `Requires=` (ufw's rules and this one never touch each other).
8. Swap 2 GB (memory safety for builds/spikes).
9. Logs: `journalctl -u breakpoint-agent -f`; journald size limits; (SHOULD) OTel exporter to App Insights with role `breakpoint-agent`.

### 14.3 Deploy & rollback
- Azure DevOps **Environment `agents` with a VM resource** (the environment registration script installs a lightweight agent that only runs deployment jobs for this environment) → deployment job copies the artifact, runs `deploy.sh`:
  1. extract to `releases/<buildId>`; 2. switch `current` symlink atomically (`ln -sfn` + `mv -T`); 3. `systemctl restart breakpoint-agent`; 4. wait until the agent heartbeat is visible via control plane API (`/api/admin/agents` with a deploy token) or `systemctl is-active`; 5. keep last 3 releases.
- `rollback.sh`: point `current` to the previous release, restart.
- Do not deploy while a run is active: `deploy.sh` checks the agent's local status file `/run/breakpoint-agent/state` and waits (max 10 min) or aborts.
- Trade-off: the environment deployment agent runs on the load VM → documented; acceptable for portfolio scale.

### 14.4 Linux troubleshooting cheat-sheet (also interview prep)
- Service: `systemctl status breakpoint-agent`, `journalctl -u breakpoint-agent --since "10 min ago"`.
- Sockets: `ss -s` (TIME_WAIT counts), `ss -tan state established | wc -l`, `ss -tanp | grep dotnet`.
- Limits: `cat /proc/$(pidof dotnet)/limits | grep "open files"`, `ls /proc/<pid>/fd | wc -l`.
- CPU/mem: `top -H -p <pid>`, `free -h`, `vmstat 1`, `dmesg -T | grep -i -E "oom|killed"`.
- Network: `curl -w "%{time_connect} %{time_starttransfer} %{time_total}\n" -o /dev/null -s <url>`, `dig <host>`, `mtr <host>`.
- Disk: `df -h`, `du -sh /var/log/journal`.
- Typical failures to reproduce and document: "too many open files" (forgot `LimitNOFILE`), ephemeral port exhaustion (`Cannot assign requested address`), agent OOM, clock skew.

---

## 15. CI/CD — Azure DevOps

### 15.1 Setup checklist
- [x] Organization + project (`pavlovus7002`), service connection `azure-coursesmith-prod` with workload identity federation (2026-12-08).
- [x] Repo: **GitHub `pavlovus/breakpoint` (public)**, branch `main` (ADR-010). [x] Connected to Azure Pipelines via the GitHub app (2026-12-12).
- [x] Parallelism: the free Microsoft-hosted grant works (first pipeline run, 2026-12-12).
- [x] Environments: [x] `production` (approval: me, added 2026-12-12 after the first run); [x] `agents` (VM resource `vm-bp-agent-01`, registration script run as `azureuser` on the VM, 2026-12-14).
- [x] Pipeline variables (set in Azure DevOps, not in the YAML, 2026-12-14): `BreakpointCiToken` (**secret**, a CI token of the project that holds the "Slowshop smoke" scenario) and `PerfGateScenarioId` (that scenario's id). The Slowshop verification token stays in Key Vault (§13.6).

### 15.2 Pipeline (`pipelines/azure-pipelines.yml`)
Triggers: PR → `Build` only; `main` → all stages.

1. **Build** (Microsoft-hosted `ubuntu-latest`)
   - `dotnet restore/build -c Release` (warnings as errors), `dotnet test` (unit + integration; Testcontainers needs Docker — available on hosted Ubuntu agents), publish test results + coverage
   - `npm ci`, `lint`, `typecheck`, `test`, `build` → copy to `Breakpoint.Api/wwwroot`
   - `dotnet list package --vulnerable --include-transitive`, `npm audit --audit-level=high`
   - `dotnet publish` Api, Agent (framework-dependent and portable, no RID: §14.2 item 3), Slowshop; `dotnet ef migrations bundle` for both DBs
   - Artifacts: `api.zip`, `agent.tar.gz`, `slowshop.zip`, `efbundle-breakpoint`, `efbundle-slowshop`, `deploy/vm/*`, `scripts/perf-gate.sh`
2. **Deploy** (deployment job, environment `production`, approval)
   - run both migration bundles; deploy `api.zip` → `app-breakpoint-pv7002`, `slowshop.zip` → `app-slowshop-pv7002` (`AzureWebApp@1`)
   - smoke: `/health/ready` on both with retries (free SQL may be resuming — 2 min budget)
3. **DeployAgent**: a hosted job starts the VM (`az vm start`, idempotent; the VM shuts down every night, §13.5) with the service connection (Contributor on the RG), then a deployment job on environment `agents` (VM resource `vm-bp-agent-01`) installs the build's `deploy.sh`/`rollback.sh` into `/opt/breakpoint-agent/bin` and runs `deploy.sh` (§14.3: waits for an active run, switches the symlink, restarts, rolls back by itself if the service doesn't come up).
4. **PerfGate** (hosted job): warms Slowshop up (`/health/ready`, a few `/api/products` calls), then `scripts/perf-gate.sh` with the secret `BreakpointCiToken` against `PerfGateScenarioId` = the "Slowshop smoke" scenario (30 s → 10 VUs, 60 s → 60 VUs, p95 < 500 ms, errors < 1 %, no expected status; ADR-043), label = commit SHA; fails the pipeline on breach; prints the report URL.
   - Demo of the gate: the queue-time parameter **`slowshopRegression`** (checkbox in "Run pipeline", default off) is written to Slowshop's `Demo__Regression` app setting by every Deploy → on: gate fails; the next run without it switches the regression off → gate passes (ADR-038).
   - Honest note in README: in a real setup the gate runs against **staging** before production; here Slowshop *is* the system under test and the control plane is the tool, so the gate guards Slowshop's releases.

### 15.3 Migrations in the pipeline
- Bundles are idempotent (apply only pending migrations) and run before app deploy; failure → stage fails, app not deployed.
- Phase A: migrations run as the **pipeline's identity** (service connection `azure-coursesmith-prod`), which already has `db_ddladmin` + read/write in both DBs (§13.6). The bundle connects with `Authentication=Active Directory Default` inside an `AzureCLI@2` task, so it uses the service connection's federated credential. **The web apps' identities never get DDL rights.** A dedicated migration principal is prepared (ADR-063): the pipeline variable `migrationSubscription`, `scripts/sql/separate-migration-identity.sql` and `docs/runbooks/migration-identity.md`; the identity itself is not created yet.

---

## 16. Observability & operations

### 16.1 Telemetry
- Control plane + Slowshop: `AddOpenTelemetry().UseAzureMonitor()` (requests, dependencies, exceptions, logs); cloud role names `breakpoint-api`, `slowshop-api`.
- Structured logs with message templates and `RunId`/`AgentId` scopes; no PII, no target headers.
- Custom `Meter("Breakpoint")` (ADR-055): `runs.started`, `runs.completed{verdict}`, `runs.failed{reason}` (timeouts included, cancelled runs not), `agent.metrics.ingest_ms` (histogram), `agent.heartbeat.lag_s{agent}` (gauge: seconds since the last heartbeat), `verification.failed{method}`. Run statuses are counted where they are announced (`RunStatusBroadcaster`), so every way a run can end is covered once. Tags have few values: never a run or user id.
- Custom `ActivitySource("Breakpoint")` (ADR-055): spans `run.start` (checks before a run), `metrics.ingest`, `summary.compute`, each with `run.id`.
- **Phase A signals (ADR-042):** request telemetry (the agent's `POST /api/agent/heartbeat` every 10 s = liveness; `…/metrics` duration = ingest latency), structured logs with stable property names (`Run {RunId} ended {Status} with verdict {Verdict} ({Trigger})`; `Reason = AgentLost` from the watchdog and from an agent restart), App Service platform metrics (`Http5xx`). Request telemetry never records a share token (paths redacted, ADR-041).
- Counting in KQL: telemetry may be sampled (Slowshop: rate-limited, 5 traces/s), so counts are `sum(itemCount)`, never `count()`.
- Agent (F-20, ADR-055): `Azure.Monitor.OpenTelemetry.Exporter`, role `breakpoint-agent`, on when `APPLICATIONINSIGHTS_CONNECTION_STRING` is in `agent.env` (optional). Sends its logs, `agent.cpu_percent`, `agent.memory_mb`, `agent.open_sockets`, `agent.metrics.post_ms`, `agent.metrics.post_failed`, and one `run` span per run, written after the run ended. **Never** a span/log per load request (would flood telemetry and cost money): no HTTP instrumentation, and the engine sends no `traceparent` (the target's sampling would follow it and record every request).
- Slowshop under load: sampling explicitly configured (e.g. 10 %) so a test doesn't exceed the 0.1 GB/day cap; documented in `docs/slowshop-bottlenecks.md`.

### 16.2 Health checks
- `/health/live` (process only), `/health/ready` (SQL with 5 s timeout; Blob once Data Protection uses it). Minimal body publicly.
- App Service health check on **`/health/live`** for both apps; `/health/ready` is called only by the pipeline smoke test and manual checks (ADR-031).

### 16.3 Alerts
Created by `scripts/ops/create-alerts.sh` (idempotent: an existing rule is left alone; `ALERT_EMAIL` comes from the environment, never from the repo). All go to action group `ag-breakpoint` (email).
1. **Agent offline** *(MUST)*: scheduled query on `appi-coursesmith-prod` every 5 min over 15 min (`docs/kql/agent-offline.kql`): heartbeats in the older 10 min but **none in the last 5 min** → fires once when an agent stops, not all the time the VM is off (it is off most of the day, ADR-042). Alert processing rule `apr-agent-nightly-shutdown` removes the email 22:55–23:20 UTC (auto-shutdown at 23:00). Auto-resolves.
2. **Control plane HTTP 5xx > 5 in 5 min** *(MUST)*: metric alert on `app-breakpoint-pv7002` `Http5xx` (total, 5 min window, every 1 min).
3. **Run lost its agent** *(SHOULD)*: scheduled query every 15 min (`docs/kql/agent-lost.kql`): any log with `Reason = AgentLost`.
4. Availability test on `/health/live` *(SHOULD)*: **not created**. Standard tests are billed per execution; the App Service health check on `/health/live` and alert 2 cover the same failure for free (ADR-042).
5. Budget alerts. *(when Cost Management is available)*

### 16.4 KQL pack (`docs/kql/`)
- Platform (`appi-coursesmith-prod`): `runs-by-verdict.kql`, `ingest-latency.kql`, `agent-heartbeat.kql`, `agent-offline.kql` (alert 1), `agent-lost.kql` (alert 3), `platform-metrics.kql`, `agent-health.kql`, `failed-requests.kql`, `trace-by-id.kql`.
- Slowshop (`appi-slowshop-prod`): `slow-dependencies.kql` (p95 by SQL statement/target), `requests-during-run.kql` (parameterised by time window — used in the demo to explain the bottleneck; the report's "Open target telemetry" link opens a similar query, F-14).

### 16.5 Runbooks + incident drill
- `docs/runbooks/incident.md`: run stuck, agent offline, "too many open files", control plane 5xx, SQL paused/slow resume — symptoms, where to look, fix, rollback.
- **Incident drill (M5 or Phase B):** break something real (e.g. remove `LimitNOFILE` → run at cap load → agent errors), detect through monitoring, fix, write a blameless postmortem `docs/postmortems/2026-12-xx-agent-fd-limit.md`.

---

## 17. Security checklist (must all be true before calling a feature done)

Last full pass: 2026-12-29, every item checked against the code and its tests, the pipeline, the GitHub settings, and for the missing VM identity the live resource; the DB roles are taken from §13.6. A new feature is checked again before it is done.

- [x] **Target verification** required before any traffic; re-checked at run start; expiry 30 days. [T]
- [x] **SSRF guard** at connect time on every connection (agent load + verifier); private/loopback/link-local/IMDS/WireServer/IPv6 equivalents blocked; DNS rebinding covered; no redirects. Table-driven tests for addresses. [T]
- [x] **Caps** enforced in control plane and agent; kill switch works. [T]
- [x] Owner isolation on every project-scoped query (global filter) + write-path checks; isolation integration test per resource. [T]
- [x] Authorization fallback policy = authenticated; anonymous endpoints explicitly marked (`/health/*`, `/r/*` shared API, login, antiforgery token, the static SPA).
- [x] Cookie `HttpOnly`, `Secure`, `SameSite=Strict`; Data Protection keys persisted.
- [x] Antiforgery on unsafe SPA calls; CI/agent endpoints use bearer schemes and are **excluded from cookie auth** (no CSRF surface).
- [x] CI tokens and agent secrets: ≥ 256-bit random, shown once, stored as SHA-256 hash, constant-time comparison, revocable/rotatable; prefix stored for lookup.
- [x] Rate limiting: login, run start, verification, agent endpoints (per agent), CI endpoints (per token).
- [x] Input validation on all DTOs; body size limits (scenario ≤ 64 KB, metrics batch ≤ 4 MB after decompression, so a small gzip body cannot inflate past it); header-name allowlist rules (FR-04 AC2).
- [x] Target headers marked secret: encrypted at rest (F-18), masked, never logged, never in shared reports or AI prompts.
- [x] Security headers on the SPA: HSTS, CSP (`default-src 'self'; connect-src 'self'` + `img-src data:`, exact policy in `SecurityHeaders`, ADR-045), `X-Content-Type-Options`, `Referrer-Policy`, `frame-ancestors 'none'`.
- [x] Secrets only in Key Vault / user-secrets / pipeline secret variables / VM env file with `0640`; secret scanning on GitHub.
- [x] Managed identity for Azure resources; VM without managed identity; least-privilege DB roles.
- [x] No PII/secrets in logs; ProblemDetails without stack traces in Production.
- [x] Dependency vulnerability scans in CI.
- [x] Audit log for run start/cancel, kill switch, agent, user and token management, share links and baselines. [T]

---

## 18. Testing strategy

| Level | Tooling | What is worth testing |
|---|---|---|
| Unit (Engine) | xUnit | histogram record/merge/percentiles on known data; aggregator second boundaries; scheduler ramp math (VUs at time t); **AddressGuard table tests** (IPv4/IPv6/mapped/edge ranges); rate limiter; CapacityAnalyzer on synthetic series; outcome classification |
| Agent vs test server | xUnit + in-process Kestrel `TestTargetServer` (configurable delay/status/close-connection) | **accuracy** (100 ms delay → p50 100–110 ms); timeouts counted as `Timeout`; connection refused → `ConnectionError`; cancellation stops VUs within limits; caps never exceeded (count requests/s at the server); no redirect following; refuses private IP target |
| Integration (Api) | WebApplicationFactory + Testcontainers SQL Server | auth/lockout/antiforgery; **owner isolation per resource**; verification flow (fake target via test server); run lifecycle + state machine; concurrent assignment (two agents, one run); **idempotent metrics ingestion** (same batch twice); watchdog transitions; CI token auth/revocation; kill switch; summary numbers on a known metrics set |
| Frontend | Vitest + Testing Library | scenario form validation, load-profile preview math, live chart reducer (appending points, late join) |
| E2E | Playwright + axe, `scripts/e2e.sh` (ADR-061) | one story through the real API, agent and Slowshop: register an agent → project → target verified with the published token → scenario → run → live share link → report → revoked link → comparison with the baseline; WCAG 2.2 A/AA rules on every page on the way, light and dark |
| Manual | production | the demo script (§21.1) twice before the interview |

Rules: tests assert behaviour, not implementation details; no mocking of EF — real SQL Server in containers; no real Azure in tests (Azurite, test server); each bug → regression test first; **no test may send traffic outside localhost**.

---

## 19. Implementation plan

Daily constraint: keep 1–2 h/day for interview preparation (Bitville second interview **Wed 16.12 11:00**, Kansakoulukatu 3). Check calendar for other calls.

### 19.1 Day 0 — Wed 9.12 evening / Thu 10.12 morning
- [x] Read this file once fully; note questions in §24.
- [x] Decide ADR-010 (GitHub public + Azure Pipelines); repo `pavlovus/breakpoint`; added `FULL_CONTEXT.md`, `CLAUDE.md`, `.gitignore`, `.gitattributes`, `.editorconfig`, `Directory.Build.props`, `global.json`, `.config/dotnet-tools.json` (2026-12-11).
- [x] SSH key: existing `~/.ssh/id_ed25519` on my MacBook is used (public part registered on the VM; private key never leaves the laptop).
- [x] Local tools: .NET 10 SDK, Node LTS, Docker, Azure CLI, `dotnet-ef`, Git. Check `dotnet --info`, machine architecture (SQL Server container is x64).
  - 2026-12-11 check: MacBook **arm64**; Node 24.10 / npm 11.6 ✅; Azure CLI 2.94 ✅; Docker 29.4 installed (daemon must be running); **only .NET SDK 11.0.101 installed** — `global.json` requires the 10.0 SDK → `brew install --cask dotnet-sdk@10` (side by side); then `dotnet tool restore` for `dotnet-ef` 10.0.16.
  - 2026-12-12: .NET SDK 10.0.405 installed ✅; `dotnet tool restore` ✅.
- [x] Azure infrastructure provisioned (§13.6), SSH key registered on the VM.
- [x] Test SSH: `ssh azureuser@57.174.224.32` (start the VM first if it was auto-shut down) — works (2026-12-12).

### 19.2 Milestones (Phase A)

**M1 — Walking skeleton, deployed (Thu 10.12)**
- T1.1 Solution scaffold: Api, Contracts, Engine, Agent, Slowshop, test projects, `Directory.Build.props` (nullable, warnings as errors), ProblemDetails, health checks, OpenAPI, OTel.
- T1.2 Minimal SPA in `wwwroot` calling `/api/auth/me` (401 handled).
- T1.3 Slowshop: products endpoints + seed + verification file endpoint.
- T1.4 Pipeline: build + test + deploy Api and Slowshop + migrations + smoke. First pipeline run verifies hosted parallelism.
- **DoD:** both apps live; `/health/ready` green against Azure SQL via managed identity; telemetry visible in both App Insights.

**M2 — Accounts, projects, targets, scenarios (Fri 11.12)**
- T2.1 Identity + cookie auth + antiforgery + lockout + rate limit; Admin user creation; seed.
- T2.2 Projects with owner isolation (global filter) + isolation tests.
- T2.3 Targets + HTTP-file verification + `AddressGuard` (used by verifier) + tests.
- T2.4 Scenario model in Contracts, validation, CRUD; UI: target page + scenario editor with load-profile preview.
- **DoD:** in prod I can create and verify the Slowshop target and save a valid scenario; FR-01–FR-04 [T] pass in CI.

**M3 — Engine + agent + run lifecycle (Sat 12.12)** ← hardest day
- T3.1 Engine: histogram (decide HdrHistogram vs own), aggregator, scheduler, VU loop, HTTP executor with `ConnectCallback` guard, rate limiter; accuracy tests vs `TestTargetServer`.
- T3.2 Agent: pull loop, heartbeat, metrics posting with retries, cancel via `continue=false`, stop when control plane unreachable.
- T3.3 Control plane: agent auth, job assignment (atomic), metrics ingestion (idempotent upsert), state machine, watchdog, start/cancel endpoints, kill switch.
- T3.4 VM: cloud-init, systemd unit, limits/sysctl, firewall, manual deploy of the agent; run a real test against Slowshop from the VM.
- **DoD:** run started via API executes on the VM against Slowshop, per-second rows appear, cancel works, watchdog marks a killed agent `AgentLost`.

**M4 — Live view + report (Sun 13.12)**
- T4.1 SignalR hub with ownership check; live charts (rps+VUs, p50/p95/p99 with threshold line, error rate); late-join history.
- T4.2 Summary computation (histogram merge), threshold verdict, CapacityAnalyzer + tests, per-step and error tables, capacity sentence.
- T4.3 Runs list, stop button, status badges.
- **DoD:** a ramp run against Slowshop `/api/products/search` shows the capacity point clearly; numbers in report match charts.

**M5 — CI gate + polish + ops (Mon 14.12, freeze 18:00)**
- T5.1 CI tokens + `/api/ci/runs` + `perf-gate.sh` + `PerfGate` stage + `DeployAgent` stage (Environment VM resource); demonstrate fail/pass with `Demo__Regression`.
- T5.2 (SHOULD) Baseline comparison; (SHOULD) App Insights link; (SHOULD) share link.
- T5.3 Alerts (agent offline, 5xx); KQL pack (≥ 3 queries); `incident.md`; `docs/slowshop-bottlenecks.md`.
- T5.4 README (§21.3) with architecture diagram, screenshots; demo data prepared (2 baseline runs, 1 failed CI run).
- **DoD:** demo script (§21.1) runs end-to-end on production twice.

**Tue 15.12 — no new code.** Rehearse the demo; read through every slice; answer §21.2 aloud in English; warm up SQL before demo; start the VM in the morning of 16.12.

### 19.3 Progress tracker (update as you go)

| Milestone | Status | Notes / date |
|---|---|---|
| Azure + DevOps infrastructure | ✅ | 2026-12-08/09, §13.6 |
| Day 0 (repo, local tools) | ✅ | 2026-12-11: repo scaffolding done; 2026-12-12: .NET 10 SDK installed, SSH to the VM works |
| M1 Walking skeleton | ✅ | 2026-12-12: pipeline created and green (Build + Deploy: migrations as the pipeline identity, zip deploy, smoke). Both apps live, `/health/ready` 200 via managed identity, telemetry visible in both App Insights, health check path `/health/live` set. First run found `dotnet ef ... -c Release` (`-c` = `--context`) → fixed to `--configuration` |
| M2 Accounts/targets/scenarios | ✅ | 2026-12-12: T2.1–T2.4 done; 190 .NET + 34 web tests green. Prod: bootstrap admin logged in (password setting removed), Slowshop target verified via Key Vault-referenced token, scenario "Slowshop smoke" saved (`GET /api/products?page=1`, 30 s → 10 VUs, 90 s → 60 VUs, p95 < 500 ms, errors < 1 %; reused by PerfGate in M5), auth cookies survive an app restart |
| M3 Engine + agent + lifecycle | ✅ | 2026-12-12: T3.1–T3.4 done; 320 .NET + 34 web tests green (incl. real agent ↔ real control plane end to end; deploy/rollback tested in a container). Prod: deployed by the pipeline; VM bootstrapped (`deploy/vm/bootstrap.sh`), agent `vm-bp-agent-01` registered and deployed manually (`deploy.sh`); DoD met: the "Slowshop smoke" run executed on the VM with per-second rows, cancel → `Cancelled`, a killed agent → `Failed(AgentLost)` by the watchdog. Still open: agent memory at cap load (§24) |
| M4 Live view + report | ✅ | 2026-12-13: T4.1–T4.3 done; 381 .NET + 48 web tests green (incl. the hub's owner check over a real WebSocket, the real agent's `finished` storing the report, and the page re-reading the series when a run ends). Prod: deployed by the pipeline (migration `AddRunSummaries`); SignalR runs over WebSockets through App Service B1 (101, `RunPoint` every second, status changes without a reload); DoD met: a ramp run against Slowshop `/api/products/search?q=bamboo` (360 s → 200 VUs, think time 1 s, p95 < 500 ms, errors ≤ 1 %) broke at ~90 s (~50 VUs) into request timeouts, the report shows the capacity point, and its totals (requests, errors, seconds, peak VUs) match the chart data. For the demo: 300 s → 80 VUs puts the break mid-run instead of spending most of it on timeouts |
| M5 CI gate + polish + ops | ✅ | 2026-12-14: **T5.1 code done** — CI tokens (table, create/list/revoke + UI tab), CI scheme (owner narrowed to one project), `/api/ci/runs` start/poll/cancel, `scripts/perf-gate.sh` (tested as a process against the real response records), pipeline stages `DeployAgent` (VM start + Environment `agents`) and `PerfGate`, parameter `slowshopRegression`; runbook `docs/runbooks/perf-gate.md`; 404 .NET + 52 web tests green. **T5.2 done** — baseline per scenario + comparison page (whole run and per step, > 10 % regressions flagged; ADR-039), App Insights link from an ended run to the target's portal Logs for its window (resource id on the target; ADR-040), share links (`/r/{token}`, hashed 256-bit token, one active per run, public allow-list view, token redacted from request telemetry; ADR-041); 447 .NET + 64 web tests green. **T5.3 done (code/docs)** — alerts scripted (`scripts/ops/create-alerts.sh`: agent offline edge-triggered with the nightly shutdown muted, 5xx metric alert, AgentLost; ADR-042), new structured logs for run end (verdict, trigger) and agent-restart AgentLost, KQL pack (9 queries, `docs/kql/`), `docs/runbooks/incident.md`, `docs/slowshop-bottlenecks.md` (its measured-results table is filled from real runs); 449 .NET + 64 web tests green. Production steps listed then: register the VM in Environment `agents`, set `BreakpointCiToken`/`PerfGateScenarioId`, push, demo fail/pass (FR-10 AC5); set the Slowshop App Insights resource id and check the link (§24); run `create-alerts.sh` and test the action group; run each KQL file once against real data; the incident drill (§16.5). **T5.4:** README written (§21.3 outline, Mermaid architecture diagram, links to every doc) + `docs/load-model.md`; then left: GIF/screenshots of a live run and the shared demo report link (placeholders commented out in the README), demo data in production (2 baseline runs, 1 failed CI run), then the demo script (§21.1) twice end to end (M5 DoD). **Production (2026-12-14):** VM registered in Environment `agents`, `BreakpointCiToken` (secret) and `PerfGateScenarioId` set; the pipeline starts the VM, deploys the agent and runs the gate. First gate runs failed on `ErrorRatePercent = 100` for a configuration reason: the scenario's step had **Expected status 500** since M2, so every HTTP 200 counted as an error (M3/M4 never looked at its verdict); cleared, profile kept as is (ADR-043). Gate demo: without the regression **Passed** (p95 294.1 ms, 0 % errors, ~95 req/s at ~56 VUs); with `slowshopRegression` p95 587.8 ms → **Failed** on `P95LatencyMs` (FR-10 AC5). Slowshop App Insights resource id set on its target, the telemetry link opens Logs; alerts created and the action group tested. **M5 done.** Not in the repo yet: the README's GIF and shared demo report link (still commented placeholders) and the measured table of `docs/slowshop-bottlenecks.md`; the incident drill stays M5-or-Phase-B (§16.5) |
| Phase A gaps | ✅ | 2026-12-29, branch `feat/close-phase-a-gaps`: security headers (ADR-045), F-18 secret headers (ADR-046), histogram retention (ADR-047), admin pages + kill switch in the header (§12.1), user creation audited, §17 checklist passed, §6.4 synced with the repo. 470 .NET + 81 web tests green; one API integration test failed once in one of three full passes and could not be reproduced (name not captured: a test that queues a second run right after a completed one). Checked in a browser against a local API, agent and Slowshop: no CSP violations, live charts over `wss:`, a stopped run and a refused start. **Deployed** 2026-12-29 (PR #2): pipeline green including `DeployAgent` and `PerfGate`, CSP and HSTS present on production. The test that failed once was found (two runs with the same `QueuedAt` were claimed in a random order) and fixed, and so was a real bug it hinted at: a claim that skipped a locked run marked the queue empty, so that run waited for the next signal. **Still to check by hand:** the sign-in on production and the first retention pass after a run |
| Phase B items | code merged (PR #3), deployment waits for the free SQL limit (2027-01-01) | 2026-12-29, branch `feat/phase-b`: F-16 (ADR-050), F-19 (ADR-051), F-17 (ADR-052), F-21, F-23 (ADR-053), F-22 (ADR-054), F-20 (ADR-055), FR-09 AC3 (ADR-056), step limits (ADR-057), live sharing (ADR-058), HTTP/2 (ADR-059), generated API types (ADR-060), Playwright E2E and accessibility pass (ADR-061), Bicep (ADR-062), migration identity prepared (ADR-063), password reset (ADR-064, branch `feat/password-reset`) |

### 19.4 Phase B (after the interview, ~1–2 weeks part-time)
~~F-16 value extraction~~ (code done 2026-12-29), ~~F-17 DNS TXT~~ (code done 2026-12-29), ~~F-18 encrypted secret headers~~ (done 2026-12-29), ~~F-19 open model (+ coordinated omission correction)~~ (code done 2026-12-29), ~~F-20 agent telemetry + custom metrics and spans~~ (code done 2026-12-29), ~~F-21 trend chart~~ (code done 2026-12-29), ~~F-22 open registration + quotas~~ (code done 2026-12-29; closed in production), ~~F-23 report export~~ (code done 2026-12-29), separate migration principal (prepared 2026-12-29, to be created in Azure), ~~Bicep (`what-if` = no changes)~~ (done 2026-12-29), ~~Playwright E2E in pipeline~~ (code done 2026-12-29), incident drill + postmortem, ~~accessibility pass (axe)~~ (code done 2026-12-29), README video.

---

## 20. Extensions backlog (Phase C, prioritized)

| # | Extension | Why it's valuable |
|---|---|---|
| E1 | **Distributed agents**: N agents share one run (VUs split, metrics merged by histogram) | the classic scaling question; the data model already supports it (merge histograms) |
| E2 | **Multi-region**: second agent VM in another region; latency per region | shows network effects; realistic for global apps |
| E3 | **Import from OpenAPI / HAR** (browser recording) to generate scenarios | removes the most tedious part for users |
| E4 | **Data-driven scenarios** (CSV of users/products), random/sequence variables | realistic load instead of hitting one cached URL |
| E5 | **Server-side breakdown** via App Insights/Log Analytics query API: show the target's slowest dependencies inside the report | turns "it's slow" into "this SQL query is slow" automatically |
| E6 | **On-demand agents**: control plane starts/stops (or creates/deletes) the VM via Azure Resource Manager; later Azure Container Instances | cost: pay only while testing |
| E7 | **AI explanation** of reports (FR-14) with strict data minimization | helps non-experts read results |
| E8 | **Scheduled runs + trend dashboards** (nightly performance tracking, regression alerts) | continuous performance monitoring |
| E9 | **Deployment slots + swap** for the control plane, zero-downtime | production practice |
| E10 | **Teams/workspaces** with roles and invitations | multi-user SaaS shape |
| E11 | **WebSocket / gRPC / SignalR target scenarios** | beyond plain HTTP |
| E12 | **Chaos mode** for Slowshop (inject latency/errors on demand) and "find the bottleneck" training game | ties to the "Break Production" idea; great demo |
| E13 | **k6 script import/export** | interoperability with the most popular tool |
| E14 | **CLI** (`dotnet tool install breakpoint`) for local runs and CI | developer experience |
| E15 | **Azure SignalR Service** + scale-out of the control plane | when more than one instance is needed |
| E16 | **Containerised agent** (Docker image, Kubernetes job) | modern deployment model |
| E17 | **PDF report with branding** for clients | consultancy use case |

---

## 21. Interview & portfolio usage

### 21.1 Demo script (≈ 3–4 minutes, production URL)
0. Before: VM started, both SQL DBs warmed up, baseline run exists, tabs pre-opened.
1. **Problem in one sentence** (15 s): "Before a release a team wants to know: will the app survive the expected traffic, and did this release make it slower?"
2. Target page: Slowshop is verified — explain why verification exists (15 s).
3. Scenario: 3 steps (list products → search → order), ramp 10 → 200 VUs over 3 min, thresholds p95 < 500 ms, errors < 1 % (20 s).
4. **Start run, watch live** (60–90 s): rps grows with users, then p95 bends upward and rps plateaus.
5. **Report** (30 s): "Slowshop handled ~X users / ~Y req/s within SLO; above that p95 rose to Z" + step table: search is the slowest.
6. **Why?** (30 s): open Slowshop App Insights for the run window → slow SQL dependency on search (full scan). Mention the fix (index / full-text).
7. **CI gate** (30 s): Azure DevOps run where `PerfGate` failed after the regression commit, and the next one passed.
8. (If asked) VM: `systemctl status breakpoint-agent`, `ss -s` during a run.
For a non-technical interviewer stop after step 5 and offer the rest.

### 21.2 Likely questions — be ready to answer without notes
- Why percentiles and not averages? Why can't you average p95s? (→ histograms, merge)
- What is the difference between a closed and an open load model? What is coordinated omission?
- Little's law — how do VUs, throughput and response time relate? Why does rps plateau?
- Why is the agent a separate machine? Why pull instead of push? How does cancel reach the agent?
- How do you stop someone from using this to attack a site? (verification, re-check, caps, SSRF, kill switch, audit, ROE)
- What is SSRF and why is 169.254.169.254 special in Azure? What is DNS rebinding?
- Why `SocketsHttpHandler` per run? What is socket exhaustion and `TIME_WAIT`? What is `PooledConnectionLifetime` for?
- What happens if the agent crashes mid-run? If the control plane restarts mid-run? (watchdog, idempotent ingestion, agent stops when unreachable)
- How would you scale to 10 agents / 100 000 rps? (E1, merge histograms, sharding, Service Bus/Event Hubs for metrics, Azure SignalR)
- Why does sync-over-async kill throughput under load? (thread-pool starvation)
- What's an N+1 query and how did you see it in telemetry?
- Why not Azure Load Testing / k6? (learning the internals, focused UX; would use managed services in a company)
- Why SQL as a queue? When would you switch? Why free-tier SQL and what are its limits?
- How did you use Claude Code, and how did you make sure the code and the numbers are correct? (accuracy tests, review rules, §0.2)

### 21.3 README outline (public)
Title + one-line pitch → live demo link + shared demo report link → GIF of a live run → what it does (4 bullets) → architecture diagram → tech stack → **safety design** (verification, SSRF, caps, ROE) → load model & accuracy (closed model, coordinated omission, accuracy test results) → CI/CD & performance gate → infrastructure & Linux agent → observability → testing → Slowshop bottlenecks (what telemetry showed, fixes) → limitations & trade-offs → roadmap (§20) → **"How this was built"**: personal project, Dec 2026, AI-assisted development (Claude Code) under explicit review rules; all code reviewed and understood by me.

### 21.4 Learning notes (fill in during development)
- [ ] C#: `async/await`, `Task` vs `ValueTask`, `CancellationToken` linking, `Channel<T>`, `Interlocked`, `Stopwatch.GetTimestamp`, `Span<T>` basics, records, nullable reference types
- [ ] .NET networking: `HttpClient`/`SocketsHttpHandler` lifetime, connection pooling, `ConnectCallback`, HTTP/1.1 vs HTTP/2, DNS caching, TLS handshake cost
- [ ] ASP.NET Core: middleware order, auth schemes (cookie + custom bearer + agent), policies, antiforgery, rate limiting, SignalR groups and auth, BackgroundService + `IServiceScopeFactory`, Options validation
- [ ] EF Core: global query filters, concurrency tokens, upsert patterns, `ExecuteUpdate`, JSON columns, migrations & bundles
- [ ] Performance concepts: percentiles, histograms (HDR), Little's law, closed vs open model, coordinated omission, saturation, thread-pool starvation, N+1
- [ ] Security: SSRF + DNS rebinding, IMDS, token hashing & constant-time compare, CSRF vs bearer auth
- [ ] Azure: App Service (Linux) + WebSockets + health check, managed identity, Azure SQL free offer & Entra auth, App Insights/KQL, alerts, VM + NSG
- [ ] Azure DevOps: stages/jobs/deployment jobs, Environments with VM resources, approvals, secret variables, workload identity service connections
- [ ] Linux: systemd units & hardening, `LimitNOFILE`, sysctl network tuning, `ss`, journald, ufw/nftables, cloud-init

### 21.5 The Azure / DevOps setup in plain words (interview-ready)
**Honesty line:** the base infrastructure was provisioned with Azure CLI in Cloud Shell together with an AI assistant (I logged in and approved everything); I can explain every decision.

**Big picture:** browser → control plane (App Service) → SQL (runs, metrics), Blob (keys), App Insights (telemetry). A Linux VM runs the load agent, which pulls jobs from the control plane and sends load to Slowshop (separate App Service plan) — the system under test with its own database and telemetry. Azure DevOps builds, deploys everything (including the agent to the VM) and runs a performance gate.

**Why each piece:** Free Trial + spending limit (no surprise charges); serverless free SQL (pay-per-use, auto-pause; cold start trade-off); Entra-only SQL auth + managed identity (no passwords anywhere); App Service = PaaS for web apps; **VM for the agent** because a load generator needs OS-level control (file descriptors, ports) and must not share CPU with what it measures; separate plan for Slowshop so load never hits the tool itself; Key Vault with RBAC (least privilege); App Insights with a daily cap (cost); OIDC service connection scoped to one RG (no secrets, small blast radius).

**Known compromises (say them first):** SQL firewall `AllowAzureServices` instead of Private Endpoint; one environment/region; resources created by CLI before Bicep; single agent; closed load model (coordinated omission) in Phase A; VM also hosts the deployment agent.

**What I'd change for real production:** Private Endpoints + VNet, separate staging, Bicep/Terraform from day one, managed/ephemeral agents (containers) started on demand, open-model engine, Azure SignalR Service, separate migration identity, alerts + on-call runbooks.

---

## 22. Decision Log (ADR summaries; full ADRs in `docs/adr/`)

| ID | Date | Decision | Alternatives considered | Reason |
|---|---|---|---|---|
| ADR-001 | 2026-12-08 | Control plane is a modular monolith (one deployable) | microservices | small scope; simplest to operate. *Amended by ADR-020: the agent is a separate process.* |
| ADR-002 | 2026-12-08 | ASP.NET Core **controllers** | Minimal APIs | closest to typical enterprise codebases; explicit attributes |
| ADR-003 | 2026-12-08 | Cookie auth (Identity) + antiforgery for the same-origin SPA | JWT in localStorage; external IdP | no token storage in JS; built-in lockout/hashing |
| ADR-004 | 2026-12-08 | Vertical slices; EF DbContext used directly; no MediatR/AutoMapper/repositories | Clean Architecture multi-project | fewer layers; EF is already UoW + repository |
| ADR-005 | 2026-12-08 | Migrations via EF bundle in pipeline, never at startup in prod | `Database.Migrate()` at startup | controlled, fails the deploy instead of the app |
| ADR-006 | 2026-12-08 | Immutable JSON snapshot — *reused:* a run stores the scenario snapshot it executed | reference to mutable scenario | results stay explainable after edits |
| ADR-007 | 2026-12-08 | SQL table as the job queue (runs) with atomic claim | Service Bus / Storage Queue | one agent, low volume; fewer resources/costs |
| ADR-008 | 2026-12-08 | Managed identity for SQL/Blob/Key Vault | connection strings with passwords | no secrets to rotate or leak |
| ADR-009 | 2026-12-08 | Bicep for IaC | Terraform; portal | Azure-native, no state file. *See ADR-018 for timing.* |
| ADR-010 | 2026-12-11 | Repo hosting: **GitHub `pavlovus/breakpoint` (public)** + Azure Pipelines via the GitHub app | Azure Repos (mirrored to GitHub) | public portfolio link without mirroring; GitHub secret scanning; Azure DevOps still demonstrated through Pipelines, Environments and approvals |
| ADR-012 | 2026-12-08 | .NET 10 LTS | .NET 11 (STS) | LTS support; App Service Linux supports .NET 10 |
| ADR-030 | 2026-12-11 | Test & tooling stack: xunit.v3 on Microsoft.Testing.Platform, plain xUnit asserts, Central Package Management, oxlint for the SPA | xUnit v2 + VSTest; FluentAssertions; ESLint | xunit.v3 is current and .NET 10's `dotnet test` requires MTP for it; FluentAssertions 8 needs a commercial license; CPM keeps EF/ASP.NET versions identical across Api and Slowshop; oxlint is what the current Vite template ships |
| ADR-031 | 2026-12-11 | App Service health probe and availability test use `/health/live` (no DB); `/health/ready` (SQL) only for the pipeline smoke test | probe `/health/ready` (§16.2 v1.2) | the probe runs every minute: a SQL check would keep the free serverless DBs from auto-pausing and burn the free vCore-seconds (§7.2); a paused DB is not a reason to recycle the instance |
| ADR-032 | 2026-12-12 | No containers for our own deployables in Phase A: the web apps ship as code (zip) to App Service's built-in .NET runtime; the agent ships as a tarball run by systemd on the VM. Docker is used only for third-party images (SQL Server in `compose.yaml` and Testcontainers) | container images on App Service (Web App for Containers) + a registry; containerised agent | Azure patches OS and runtime for code-based apps, while images would need a registry (ACR ≈ $5/month), a build/scan step and our own base-image patching; the agent must expose Linux-level control (systemd, `LimitNOFILE`, sysctl) that is part of the project's purpose (§1.2, §14); build parity already comes from `global.json`, central package versions and tests on real SQL Server. Revisit with E16 (containerised agent); `dotnet publish /t:PublishContainer` would build images without a Dockerfile |
| ADR-033 | 2026-12-12 | Own log-linear latency histogram (`Breakpoint.Engine.Metrics.LatencyHistogram`): µs values, exact below 2 048 µs, above that 1 024 linear sub-buckets per power of two (relative error ≤ 1/1024 ≈ 0.1 % = 3 significant digits), range 0–60 s (larger values clamp to 60 s), exact max kept; sparse varint encoding for the agent protocol and `varbinary` storage | `HdrHistogram` NuGet | the NuGet package has not been updated since 2017 (no .NET 10 testing, unmaintained dependency in the measurement core); the needed subset (record, merge, percentile, encode) is ~200 lines that can be fully unit-tested with known input (§0.2 rule 11) |
| ADR-034 | 2026-12-12 | A **quiet DB while idle**: an idle agent (long poll every 20 s, heartbeat every 10 s) causes no SQL queries. In memory, single instance: a versioned "work may be queued" signal (set on run start/re-queue, cleared only when a check found the queue empty at the same version), agent credentials cached for 5 min (invalidated on rotate/disable), heartbeats kept in memory (persisted only on the first heartbeat after start or a version change), the kill switch cached. The watchdog queries only while runs may be active | query the DB on every poll/heartbeat | the free serverless SQL auto-pauses only after an hour without connections; a poll every 20 s would keep it awake 24/7 and burn the monthly free vCore-seconds (§7.2, ADR-031). Single instance (B1) makes in-memory state correct; with scale-out (E15) this moves to Azure SignalR / a shared store |
| ADR-035 | 2026-12-13 | The run summary (`RunSummary` JSON) is a **cache** of the `RunSecond` rows: written in the transaction that ends the run on the agent's `finished`, computed on first read for runs ended another way (watchdog, agent restart), deleted when metrics arrive for an ended run; the verdict is a column on `Run`, set with the terminal status. The statistics (merge, windows, capacity, sentence) are a pure `Breakpoint.Engine.Analysis` library, unit-tested with known input; stored histograms are merged straight from their encoded form (`LatencyHistogram.AddEncoded`) | compute only at completion (§10 v1.6); compute on every read; separate `RunStatusCode` table | a run can end in five places (agent, watchdog, cancel, kill switch, restart), and late batches may still arrive: a cache that is rebuilt when missing is correct in all of them without touching each path; the status-code breakdown is only ever read together with the summary. A 10-min run is ≤ 6 600 rows, merged in well under a second (§5) |
| ADR-036 | 2026-12-13 | Live view: SignalR hub `/hubs/runs`, groups `run:{id}` joined after an owner check; metrics ingestion broadcasts the second it stored; every run status change is broadcast by one EF Core `SaveChanges` interceptor (which sees every tracked change of `Run.Status`/`CancelRequested`), the atomic claim notifies explicitly. The SPA joins, then loads history over REST and merges by second; while a run is active it also re-reads the run every 5 s (missed events during a reconnect) | broadcast from each of the places that change a status; polling only; Azure SignalR Service | one place can't be forgotten when a new transition is added; join-then-fetch makes late joins gap-free; single B1 instance needs no backplane (E15 when scaling out) |
| ADR-037 | 2026-12-14 | CI tokens: `bp_<12 hex prefix>_<256-bit base64url secret>`, shown once, SHA-256 of the whole token stored, looked up by the unique prefix, compared in constant time; revocable (row kept), at most 20 active per project. Scheme `CiToken` (`Authorization: Bearer`) is accepted only by `/api/ci/*`; its principal is the **project owner** (`NameIdentifier`) plus claims `ci_project` and `ci_token`, so the owner query filter and the daily quota apply unchanged, and every CI lookup is additionally limited to the token's project. `LastUsedAt` is written at most once a minute; no credential cache (CI calls happen only while a pipeline runs, so ADR-034 is unaffected) | the token as its own principal with a second query filter; JWT; caching like agent keys | one isolation mechanism instead of two: a token can never reach more than its owner could, and the project check narrows it to one project; revocation takes effect on the next call |
| ADR-038 | 2026-12-14 | Pipeline agent and gate stages: `DeployAgent` starts the VM with `az vm start` before the deployment job on Environment `agents` (VM resource); `PerfGate` runs `perf-gate.sh` on a hosted agent after a Slowshop warm-up. The regression demo is a queue-time parameter `slowshopRegression` that every Deploy writes to Slowshop's `Demo__Regression` | start the VM by hand before each push; set the app setting by hand / from a PR | the VM is off every night (cost), and a deployment job waiting for an offline VM would hang the pipeline; the service connection already has Contributor on the RG. A parameter that every deploy writes can't be left on by accident, and the fail/pass demo is two clicks |
| ADR-039 | 2026-12-14 | Baseline = `Run.IsBaseline` with a filtered unique index on `ScenarioId` (one per scenario, enforced by SQL); marking clears the previous one in the same transaction. The comparison reads both runs' report summaries (ADR-035) and computes deltas with a pure `Breakpoint.Engine.Analysis.RunComparison` (unit-tested); regression = worse by > 10 % (error rate from 0: ≥ 0.1 %) | a `ScenarioBaseline` table; comparing raw seconds again; comparing only the whole run | the index makes "one baseline" a database fact; the summaries already hold every number compared, so a comparison is two cached reads; per-step deltas are what tells *which* endpoint got slower |
| ADR-040 | 2026-12-14 | F-14 telemetry link: the target stores the App Insights **resource id** (validated shape), the server builds a portal Logs deep link (`AnalyticsBlade … AnalyticsShareLinkToQuery`, query gzip + base64, ISO time span) for `[start − 1 min, (end or now) + 1 min]`; served by its own endpoint, not inside the report | a free-form URL on the target; the link inside `RunReport`; App Insights REST API data inside Breakpoint | a free URL would let any user put an arbitrary link (phishing, `javascript:`) into reports; the id is all the portal needs. Outside the report, the shared view (F-15) never reveals the subscription id. Reading telemetry through the API would need credentials for someone else's resource; the portal uses the viewer's own access. The portal link format is not a documented contract (verify in prod, §24) |
| ADR-041 | 2026-12-14 | F-15 share links: `bps_` + 256 random bits (base64url), SHA-256 stored with a unique index and looked up by hash; at most one active link per run (filtered unique index), a new link revokes the old one in the same transaction; only ended runs; revoke keeps the row (audit). Public endpoint answers an allow-list DTO (report, series, thresholds, name, origin, label, times) | storing the token to show it again; a signed (HMAC) token with no table; sharing live runs | a stolen database must not yield working links; revocation needs a row anyway, so signing saves nothing; a DTO built for the public view can't leak a field added to the owner's view later. Live sharing needs the hub to accept share tokens (Phase B, FR-07 AC1) |
| ADR-042 | 2026-12-14 | Phase A operations use the telemetry that already exists (heartbeat requests, structured logs with stable properties, App Service metrics) instead of a custom `Meter`/`ActivitySource`; alerts are scripted with `az` (`scripts/ops/create-alerts.sh`). The agent-offline alert is edge-triggered (had heartbeats, then none for 5 min) with the nightly auto-shutdown suppressed; no availability test | custom metrics now; a level-triggered "no heartbeat for 5 min" alert; a standard availability test; Bicep for the alerts | the requests already carry every signal the MUST alerts need, at no extra ingestion; the VM is deallocated most of the day, so a level alert would email all night and teach me to ignore it; standard tests cost per execution while the health check is free; Bicep for all resources is planned after M5 (ADR-018), alerts move there with the rest |
| ADR-043 | 2026-12-14 | The gate scenario "Slowshop smoke" keeps the profile it has in production: 30 s → 10 VUs, 60 s → 60 VUs (90 s planned), think time 500 ms, p95 < 500 ms, errors < 1 %, no expected status (any 2xx/3xx). Measured on 2026-12-14: healthy p95 294–348 ms, with `Demo__Regression` 588 ms | the 30 s + 90 s profile written in §15.2 before M5 | the separation between healthy and regressed was measured on this profile, and a longer stage at 60 VUs would raise both numbers and shrink the healthy margin under B1 noise; the gate also takes 30 s less per pipeline |
| ADR-044 | 2026-12-14 | SPA visual system: semantic colour tokens (light + system dark) in `web/src/index.css` (Tailwind v4 `@theme`), Archivo variable font self-hosted as two woff2 subsets (latin, latin-ext) bundled by Vite, hand-drawn inline SVG icons, motion only in CSS + View Transitions API (`viewTransition` on router navigations), `prefers-reduced-motion` respected | an animation library (Motion/Framer), an icon package, Google Fonts CDN or `@fontsource` packages, keeping Tailwind's default slate/Inter-like look | no new npm packages (§0.2 rule 3); a font CDN would add a third-party request (privacy, and the planned CSP `default-src 'self'`, §17); the router and browser already animate page changes; one variable font file per subset covers every weight and width the UI uses (~90 KB each) |
| ADR-045 | 2026-12-29 | Security headers on every response from one middleware: CSP `default-src 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'`, `nosniff`, `Referrer-Policy: no-referrer`; HSTS one year for this host outside Development. Only Scalar (`/scalar`, Development) is exempt from the CSP | `connect-src 'self' wss:` (§17 before v1.10); headers in App Service configuration; a NuGet package | browsers match same-origin `wss:` with `'self'`, while a bare `wss:` would allow a WebSocket to any host; in code the headers are covered by tests and also apply locally; `no-referrer` because a shared report's URL is a credential (ADR-041) |
| ADR-046 | 2026-12-29 | F-18 secret headers: `StepHeader` gains `isSecret` + `secretId`; the value is encrypted with ASP.NET Core Data Protection **in place, inside the definition JSON**, so the run snapshot (ADR-006) copies ciphertext. Decrypted only to validate on save/start and in the agent's job. The API never returns a secret, only its `secretId`, which a save sends back to keep it; keeping is refused when the target changed. The application name is pinned (`breakpoint`), keys stay in App Service's persisted `%HOME%` folder. An unreadable secret refuses the start with a clear message | a separate table of secrets; Key Vault per secret; returning the value to its owner; matching kept secrets by step position | no schema change and snapshots stay self-contained; Key Vault would add a call and cost per run for test tokens; a stolen session or a database copy must not yield the secret; positions change when steps are moved. The pinned name keeps secrets readable if the app's path changes; it signs every user out once when deployed |
| ADR-047 | 2026-12-29 | Histogram retention: when the watchdog finds no active run left, it empties the `RunSecond` histograms of runs that ended more than 30 days ago (`Runs:HistogramRetentionDays`), one run at a time, and stops as soon as a new run is queued. The report is stored first; `Run.HistogramsPurgedAt` marks the run, whose summary is from then on the only source and is never recomputed or dropped. Per-second percentiles and counts stay, so charts, reports and comparisons keep working | a daily timer; deleting the rows; SQL Agent / an Azure job | a timer would wake the free serverless database every day for nothing (ADR-034), while after a run it is awake anyway; without the mark, a later summary format bump would silently recompute old reports from empty histograms |
| ADR-048 | 2026-12-29 | Agent VM resized to `Standard_D2ls_v5` (2 vCPU, 4 GB, ≈ $0.091/h; replaces the size of ADR-028). `az vm start` fails with `AllocationFailed` when the region has no room for a size: check that before a demo or a deploy (`DeployAgent` starts the VM too) and resize with `az vm resize` if it lasts | wait for `Standard_B2ats_v2`; `Standard_B2als_v2` (also refused) | after two weeks deallocated, Sweden Central had no capacity for the Basv2 series, so no run could start; a deallocated VM reserves nothing. About 9× the hourly price of `B2ats_v2`, limited by the nightly shutdown; go back when capacity returns. Compare new runs with baselines from the old size with care |
| ADR-029 | 2026-12-11 | Toolchain pinned in the repo: `global.json` (SDK 10.0.x, `rollForward: latestFeature`), `dotnet-ef` as a local tool (`.config/dotnet-tools.json`, 10.0.16) | global tools; unpinned SDK | same SDK/tool versions on the laptop and in the pipeline (`UseDotNet@2` with `useGlobalJson`, `dotnet tool restore`); a newer SDK on the machine (11.x) can't silently change the build |
| ADR-014 | 2026-12-08 | Azure Free Trial ($200/30 days, spending limit ON) | Azure for Students; PAYG | Students offer rejected; no surprise charges; deadline ~2027-01-07 |
| ADR-049 | 2026-12-29 | Let the Azure Free Trial end (~2027-01-07) without upgrading to pay-as-you-go. Until then: finish the work, take screenshots, record a video, make an impressive README with both, and write a LinkedIn post. Revive the project when needed | upgrade to pay-as-you-go now | no monthly cost while nobody uses the project; screenshots, video and the README show it without a live deployment. The live app stops when Azure disables the subscription |
| ADR-015 | 2026-12-08 | Region Sweden Central | cheapest region | < $1/month difference; EU data; SQL free offer region fixed per subscription |
| ADR-016 | 2026-12-08 | DevOps → Azure via workload identity federation, scoped to the RG, not authorized for all pipelines | SP with secret; subscription scope | no secret; small blast radius; explicit pipeline authorization |
| ADR-017 | 2026-12-08 | SQL firewall `AllowAzureServices` + Entra-only auth | Private Endpoint + VNet | cost/time; known compromise documented |
| ADR-018 | 2026-12-08 | Infra created manually with `az` first; Bicep mirrors it later | Bicep first | time pressure; drift checked with `what-if` |
| ADR-019 | 2026-12-09 | **Project topic: load & performance testing platform (Breakpoint)** | e-learning authoring tool; code auto-grader; incident management platform; codebase analytics; release-notes generator | demo understood by non-technical interviewers; every stack part used for a real reason (Linux VM as load generator, DevOps performance gate, monitoring for root cause); maps to "maintaining customer apps / catching regressions before release" |
| ADR-020 | 2026-12-09 | Agent is a separate .NET Worker Service on its own VM, **pull-based** HTTPS protocol; cancel via metrics response | agent inside control plane; push (control plane → agent) | measurement isolation; no inbound ports on the VM; same pattern as CI agents; simpler security |
| ADR-021 | 2026-12-09 | Closed model (virtual users) first; open model (arrival rate) in Phase B | open model first | closed model is simpler and maps to "N users"; coordinated omission documented honestly |
| ADR-022 | 2026-12-09 | Per-second, per-step **histograms** (µs, 3 significant digits); no raw per-request storage | store every request; store only averages | exact percentile merging, bounded storage, fits free SQL. Library: HdrHistogram if healthy for .NET 10, else own implementation (decide in M3) |
| ADR-023 | 2026-12-09 | Ownership verification via HTTP file (DNS TXT later), re-checked at every run start | no verification; one-time verification | abuse prevention; ownership can change; `*.azurewebsites.net` hosts can't add DNS records but can serve a file |
| ADR-024 | 2026-12-09 | Demo target Slowshop on its **own** App Service plan | same plan as control plane | load would starve the control plane and distort the demo |
| ADR-025 | 2026-12-09 | Internal resource names keep the legacy prefix `coursesmith` (RG, SQL server, Key Vault, storage, logs, service connection); public web app names use `breakpoint`/`slowshop`. **VM without managed identity** | recreate everything with new names | Azure resources cannot be renamed; recreating the RG would also require a new service connection; internal names are invisible to users. No MI on VM → IMDS has nothing valuable even if the SSRF guard failed |
| ADR-028 | 2026-12-09 | Agent VM size `Standard_B2ats_v2` (2 vCPU, 1 GB, burstable, ≈ $7/month) + 2 GB swap | `Standard_B2s` (≈ $32/month), `Standard_B2als_v2` (4 GB, ≈ $28/month) | cheapest 2-vCPU option; tests are short (≤ 10 min) so burst credits suffice; resize to `B2als_v2` if memory/CPU limits distort results (agent CPU monitor flags it) |
| ADR-026 | 2026-12-09 | Hard caps (200 VUs, 300 rps, 600 s, 1 run/agent), only verified targets, positioned as capacity/SLO testing | no caps | Microsoft Cloud penetration-testing rules prohibit DoS testing; caps also protect cost and the demo target |
| ADR-027 | 2026-12-09 | Closed registration in Phase A (Admin creates users) | open registration | a public load tool attracts abuse; open registration needs quotas + email confirmation (F-22) |

| ADR-050 | 2026-12-29 | F-16 value extraction: `ScenarioStep.extract` + `{{name}}` placeholders. Own small JSON path (names and `[n]`), no expressions. Values are strings, numbers or booleans, non-empty, ≤ 4096 characters, without control characters. They are escaped for where they go: percent-encoded in the path, JSON-escaped in a JSON body, percent-encoded in a form body. The origin is checked again on the final URL of every request; a URL over 16 KB or a body over 256 KB stops the run. A missing value is a new outcome `ExtractionError`, counted as an error, and ends the iteration. The body is buffered only for steps with a JSON extraction and parsed after the latency was taken | a JSONPath package; regular expressions; sending later steps with an empty value; stopping the run on the first missing value | covers "log in, then use the token" and "create, then read by id" without a dependency; a response comes from outside, so its values must not be able to change the host, inject a header or break out of a JSON string; requests with a missing value would measure the target's error page. A literal `{{word}}` in a scenario is now always a placeholder |
| ADR-051 | 2026-12-29 | F-19 open model: `loadModel: Open` with `targetArrivalsPerSecond` per stage. What arrives is a **user** who runs all steps once, not a request. Arrivals beyond 200 users in progress wait and are timed from their planned arrival; nothing is dropped. The report measures load as new users/s | arrivals = single requests; dropping arrivals like k6 does; unlimited concurrency; correcting closed-model numbers afterwards | values passed between steps (F-16) need a user who does them in order; with one step both meanings are the same. Dropped arrivals would hide exactly the waiting a real user sees. The 200-user cap protects target and agent and stays |
| ADR-052 | 2026-12-29 | F-17 DNS verification: TXT record at `_breakpoint-verify.<host>` **plus** any HTTPS answer from the origin through the SSRF guard with a certificate that is valid for the host. The method is chosen per target; the file stays the default | the TXT record alone; accepting a record of a parent domain; trying both methods every time | a TXT record proves control of the domain, not of the server it points to: with the record alone, anyone could point their own domain at somebody else's address and load-test it. A certificate for the host shows that the server really serves it. Exact host only, so whoever controls a parent zone is not assumed to own every app under it |
| ADR-053 | 2026-12-29 | F-23 export: the browser builds the Markdown from the report it already shows; PDF = the browser's own print dialog with print styles | a PDF library or headless browser on the server; a `report.md` endpoint | no new package, no extra load on B1, no new public endpoint that has to repeat the share-token rules; the export can't leak more than the page. A `report.md` for pipelines can come later if somebody needs it |
| ADR-054 | 2026-12-29 | F-22 open registration, **off by default**: an emailed link first, name and password behind it; the token is stateless (Data Protection, 24 h); plain SMTP with `System.Net.Mail`; public URL from configuration; `MaxUsers` (50) and 100 messages a day; an account can be disabled by an admin | password at sign-up + "confirm your email" flag; Azure Communication Services SDK; Entra External ID / social login | with the password chosen first, someone can prepare an account for a stranger's address and wait until its owner confirms it; the two-step form has no unconfirmed accounts to clean up either. SMTP works with every provider (ACS too) without a package. ADR-027 stands: opening production is a separate decision (abuse, one agent, mail provider). No password reset yet: an admin has to help |
| ADR-055 | 2026-12-29 | F-20 + the custom metrics and spans ADR-042 put off: few-valued tags, statuses counted in the `SaveChanges` interceptor, heartbeat lag as an observable gauge; the agent exports with the exporter package only, its connection string is optional, and its run span is written **after** the run | counting at each place a run ends; `HttpClient` instrumentation in the agent; a span open during the run; sending `traceparent` to targets or the control plane | a new way to end a run can't forget to count; instrumentation or a current span would make `HttpClient` trace every load request, which costs the generator CPU and, through the parent-based sampling of the target, stores every request there; correlation goes through the run id in both logs instead |
| ADR-056 | 2026-12-29 | The regression limit of the CI gate is a parameter of the poll, evaluated on read; nothing is stored | a column on the run and a verdict that includes the baseline check; a limit in the scenario's thresholds | the baseline can change after the run, so a stored verdict would either go stale or need a frozen copy of the baseline; how much noise a pipeline tolerates is the pipeline's decision, and the run's page keeps one meaning of "Passed" |
| ADR-057 | 2026-12-29 | Step limits: `ScenarioStep.Thresholds`, the same type as the run's, as extra checks in the same list (`stepName` set); no part in the capacity estimate; a step without requests fails them; no new report format version | a p95 number per step only; capacity windows that also judge every step; "no data" counts as passed | one type means one validation and one editor; 10 s windows of a single step hold few requests, so their p95 jumps around and would invent breaches; a checkout nobody reached must not turn the gate green; older summaries simply have no such checks |
| ADR-058 | 2026-12-29 | Live sharing by polling: a link can be made while the run is active, `GET /api/shared/{token}` answers `report: null` plus the series so far, and the page asks every 5 s until the run ends or the link is gone; per-IP limit 60 → 120/min. Changes "only ended runs" of ADR-041 and the share token on the hub (FR-07 AC1) | an anonymous hub joined with the token | one public endpoint keeps one allow-list and one check of the token, so a revoked link stops within one poll with nothing to evict; anonymous WebSockets on a B1 plan would need their own connection limits; a viewer doesn't need one-second updates, the owner's page still has them |
| ADR-059 | 2026-12-29 | HTTP/2 is a yes/no option of the scenario; the agent offers both versions and stops the run when the answer comes over HTTP/1.1 | a silent fallback; offering only HTTP/2; an enum of versions with HTTP/3 | a fallback would label HTTP/1.1 numbers as HTTP/2; a server that refuses the handshake would show up as nameless connection errors; HTTP/3 needs `libmsquic` on the VM and UDP through the guard, which only covers TCP connects |
| ADR-060 | 2026-12-29 | SPA types generated from a committed OpenAPI document; an integration test compares the document with the API, the pipeline compares the types with the document. The generator sits in its own package `web/openapi` with TypeScript 5 | hand-written types; fetching the document from a running API in the build; `npm overrides` to force the generator onto TypeScript 7; a build-time document package for .NET | a DTO change now fails a check instead of a page; both files show the API change in the diff; the generator uses the TypeScript 5 compiler API, which TypeScript 7 no longer has; the test host can already build the document, so no new NuGet package |
| ADR-061 | 2026-12-29 | E2E: a shell script starts a throwaway SQL Server container and the API, one Playwright test starts the agent and Slowshop and walks through the product; `@axe-core/playwright` (MPL-2.0, dev only) checks each page. Session cookies are `SameAsRequest` in Development only | many small E2E tests with stubbed data; Docker Compose for the apps; Playwright for .NET; a manual accessibility checklist only | the unit and integration tests cover the parts, this one covers that they fit together, for one minute of build time; starting Slowshop from the test lets it publish the real token, so the verification is real too; the test found that signing in failed over the Vite dev server's http, which nothing else runs |
| ADR-062 | 2026-12-29 | Bicep mirrors the existing resources, one module per concern; checked with a read-only `what-if` by hand, not deployed by the pipeline. App settings stay outside | Deployment Stacks; generated templates (`az group export`); deploying the infrastructure in the pipeline | an export is unreadable and full of read-only values; the trial ends in January 2027 (ADR-049), so the files serve to rebuild the environment later, and a deployment now could only break a working one; managing app settings would overwrite what the pipeline and the owner set |
| ADR-063 | 2026-12-29 | Migrations get an identity of their own, with Reader in Azure and `db_ddladmin` + read/write in the databases; the deploying identity then loses its database users. A pipeline variable selects the connection, so the switch is one line | leaving both in one connection; migrating at app start | a leaked deployment connection would no longer reach the data, and a leaked migration connection could not replace the apps; the web apps must never get DDL rights (§7.3) |
| ADR-064 | 2026-12-29 | Password reset with a stateless one-time link (Data Protection; account, expiry and security stamp). An administrator can always make one and pass it on; with SMTP configured people get it by email themselves. The email settings (`PublicUrl`, daily limit) moved from `Registration` to `Email`: having `Email__SmtpHost` is the switch. The answer to a request is always 202 and the message goes out after it | email only; an administrator types a new password; Identity's own token provider; signing in through the link | works in production today, without a mail provider, and the administrator never learns the password; the stamp changes with every password change and disable/enable, so a link works once with nothing stored; a synchronous send would reveal by its duration which addresses have accounts. Accepted: a lost message is only logged; CI tokens survive a reset (they are revoked separately). Replaces "No password reset yet" in ADR-054 |
| ADR-065 | 2026-12-29 | The name stays "Breakpoint" | rename before showing the project | a portfolio project does not compete with the tools of the same name found in §24; a commercial product would need another name and a trademark search |
| ADR-066 | 2026-12-29 | Production stays without a mail provider and with registration closed (confirms ADR-027) | Brevo's free SMTP plan (300 messages a day); Azure Communication Services | an administrator's link covers a forgotten password (ADR-064); open registration would give strangers the only agent and the free SQL allowance, which one busy day in December more than half used up. To change it: the `Email__*` settings, then `Registration__Enabled` |

*(Add new rows whenever a decision changes. Never delete old rows — mark them "Superseded by ADR-0xx".)*

---

## 23. Risks & mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| **M3 (engine + agent) is the hardest day** | no working core by Sunday | engine first with tests vs local test server; VM setup scripted; cut order §3 |
| Measurement inaccuracy (agent overhead, GC, CPU saturation) | wrong numbers in the demo | accuracy test in CI; agent CPU monitor + "unreliable" flag; Server GC; avoid allocations in hot path |
| Misuse / legal (load testing third-party sites) | account suspension, harm to others | verification + re-check, caps, SSRF guard, closed registration, kill switch, audit, ROE-compliant positioning (ADR-026) |
| SSRF to IMDS/WireServer from the agent | credential/metadata leak | connect-time AddressGuard, no redirects, VM without MI, nftables second layer, tests |
| Hosted parallelism not working | pipeline can't run | first pipeline in M1; fallback self-hosted agent on laptop |
| Free SQL auto-pause → slow first requests | flaky smoke tests/demo | retries; warm-up before demo; no 24/7 pollers |
| Telemetry volume during load tests | daily cap hit → no telemetry in the demo | sampling on Slowshop; no per-request agent telemetry; cap visible in runbook |
| VM cost / forgotten VM | credit burn | auto-shutdown; deallocate when idle; budget alert |
| **Free Trial ends ~2027-01-07** | services disabled, demo link dead | decided (ADR-049): no PAYG; screenshots, video, README and a LinkedIn post before the deadline, revive when needed |
| B1 Slowshop behaves differently day to day (noisy neighbours, cold starts) | inconsistent demo numbers | warm-up run before the demo; compare against baseline from the same day; mention variability honestly |
| Scope too big for 5 days | half-finished demo | MUST list is the product; SHOULDs are optional; freeze Mon 18:00 |
| Code generated faster than understood | weak interview answers | §0.2 review rules; learning notes; Tuesday read-through |
| No direct e-learning domain fit with Bitville | weaker "I know your business" angle | story: consultancies maintaining client apps need exactly this before releases |

---

## 24. Open questions & assumptions (verify, then move answers into the relevant section)

- [x] Is 1 GB RAM (`B2ats_v2`) enough for the agent at cap load? → No longer relevant: the VM has 4 GB since ADR-048. Measure it if the VM ever goes back to 1 GB.
- [x] `HdrHistogram` NuGet: maintained? → **No** (last NuGet release 2017) → own histogram (ADR-033).
- [x] .NET 10 runtime installation on Ubuntu 24.04 (Ubuntu feed vs Microsoft feed) → **Ubuntu archive** has `dotnet-runtime-10.0` (§14.2 item 3).
- [x] App Service B1: WebSockets + Always On available (expected yes) — verify SignalR works through it. Verified 2026-12-13 (M4): the hub connects over WebSockets (101), no fallback transport.
- [x] Azure DevOps Environment VM resource with a personal MSA-based org — registration script works on Ubuntu 24.04? → **Yes** (2026-12-14): run as `azureuser`, no tags; the `DeployAgent` stage deploys through it.
- [x] Does `Authentication=Active Directory Default` work as-is on App Service with the chosen SqlClient version? → **Yes** (2026-12-12): the web apps reach SQL with their managed identities, and the migration bundles in `AzureCLI@2` with the service connection's federated credential.
- [x] Hosted parallelism really runs (first pipeline) → yes (2026-12-12).
- [x] F-14: does the generated portal link open Logs on the Slowshop App Insights with the query and the run's time span? (Format from the portal's share-link scheme, ADR-040; compare with "Copy link to query" if not.) → **Yes** (2026-12-14), from a run of "Slowshop smoke".
- [x] Exact wording of the current Microsoft Cloud penetration testing rules of engagement regarding load tests of own resources — link in README. → Checked 2026-12-29 (<https://www.microsoft.com/en-us/msrc/pentest-rules-of-engagement>): "Performing Denial-of-service testing" and "automated testing that generates excessive traffic" are prohibited; "Generating traffic to test surge capacity within your applications" and "Simulating high traffic loads on your web application hosted on Azure" are encouraged. ADR-026 stands.
- [x] GitHub vs Azure Repos → GitHub public (ADR-010).
- [x] Product name "Breakpoint" — conflicts with existing products? (working title) → A web search on 2026-12-29 (not a trademark search) found: an open-source load/edge-case testing CLI of the same name (`padhisiddharth/breakpoint`, npm `breakpoint-tester`), a load-testing product feature (FlashPerf Breakpoint), BrowserStack's testing conference, several IT companies, and "breakpoint testing" as the common term for this kind of test (k6, Azure Load Testing). Fine for a portfolio project; a product would need another name. **Decided: the name stays** (ADR-065).
- [x] Data Protection keys in production: on App Service they default to `%HOME%/ASP.NET/DataProtection-Keys` (persisted, shared storage) — verify after the first deploy that a restart keeps users signed in; otherwise add `PersistKeysToAzureBlobStorage` (§6.3) before the demo. → **Restart keeps users signed in** (2026-12-12); Blob persistence not needed for one instance (revisit with scale-out, E15).
- [x] `Testcontainers.MsSql` on arm64 → works under Rosetta (M1/M2 integration tests run locally).
- [x] OS/architecture of my laptop → macOS **arm64** (Apple Silicon). The `mcr.microsoft.com/mssql/server` image is x64-only → runs under Rosetta emulation in Docker Desktop (enable "Use Rosetta for x86_64/amd64 emulation").

---

## 25. Glossary

- **Load test** — sending a controlled amount of traffic to a system to measure behaviour under expected/peak load. **Stress test** — increasing load to find the limit. **Soak test** — moderate load for a long time (leaks).
- **Virtual user (VU)** — a simulated user executing the scenario in a loop.
- **Closed model** — fixed number of concurrent users; new requests start only after previous ones finish. **Open model** — requests arrive at a fixed rate regardless of responses (closer to real internet traffic).
- **Throughput (rps)** — requests completed per second.
- **Latency percentiles (p50/p95/p99)** — the value below which 50/95/99 % of requests completed. p95 = "1 in 20 requests is slower than this".
- **Histogram (HDR)** — compact structure storing counts of values in buckets with bounded relative error; histograms can be merged exactly.
- **Little's law** — `L = λ × W` (concurrency = throughput × time in system).
- **Coordinated omission** — measurement error where a load generator waits for slow responses and therefore under-samples bad latency.
- **Saturation / capacity point** — load level where adding more load no longer increases throughput and latency rises sharply.
- **SLO** — service level objective, e.g. "p95 < 500 ms and errors < 1 %".
- **Performance gate** — CI step that fails a release when performance thresholds are breached or performance regressed versus a baseline.
- **SSRF** — server-side request forgery: tricking a server into sending requests to internal addresses. **IMDS** — Azure Instance Metadata Service at `169.254.169.254`, can issue managed identity tokens to the VM. **DNS rebinding** — a hostname resolves to a public IP at validation time and to a private IP at connect time.
- **TIME_WAIT / ephemeral ports** — closed TCP connections linger; a load generator opening many connections can run out of local ports.
- **N+1 query** — one query for a list plus one extra query per item.
- **Thread-pool starvation** — blocking calls (`.Result`) occupy thread-pool threads, so new work waits; latency explodes under load.
