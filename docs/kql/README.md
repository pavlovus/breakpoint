# KQL pack

Queries for Application Insights → **Logs** (FULL_CONTEXT §16.4). Open the right resource first: each file names its scope.

| File | Scope | Answers |
|---|---|---|
| `agent-heartbeat.kql` | `appi-coursesmith-prod` | Is the agent alive, and when did it go quiet? |
| `agent-offline.kql` | `appi-coursesmith-prod` | Alert 1: an agent stopped sending heartbeats in the last 5 min |
| `agent-lost.kql` | `appi-coursesmith-prod` | Alert 3: runs that failed because their agent died or restarted |
| `runs-by-verdict.kql` | `appi-coursesmith-prod` | How many runs passed or failed, manual vs CI (how often the gate fails) |
| `ingest-latency.kql` | `appi-coursesmith-prod` | How long the control plane takes to store a metrics batch |
| `failed-requests.kql` | `appi-coursesmith-prod` | Which endpoints fail, and with which exceptions |
| `agent-health.kql` | `appi-coursesmith-prod` | CPU, memory and sockets of the agent, how long its metrics posts take, and its runs |
| `platform-metrics.kql` | `appi-coursesmith-prod` | Runs by outcome, ingestion time, heartbeat lag, failed verifications |
| `trace-by-id.kql` | either | Everything that happened in one request (`operation_Id`) |
| `slow-dependencies.kql` | `appi-slowshop-prod` | Which endpoints spend the most time in SQL, and how many SQL calls each request makes (N+1) |
| `requests-during-run.kql` | `appi-slowshop-prod` | The target's side of one load test window |

Conventions:

- **Count with `sum(itemCount)`, never `count()`.** Telemetry can be sampled (Slowshop keeps 5 traces/s under load), and each stored row then stands for `itemCount` calls. Sampling keeps or drops whole operations, so per-request ratios (SQL calls per request) stay correct.
- Log queries filter on structured properties (`customDimensions.Reason`, `.Verdict`, …), which the code keeps stable and covers with tests; the message text is only a fallback.
- Share links never appear in `url`: the API replaces the token with `[redacted]` (ADR-041).
