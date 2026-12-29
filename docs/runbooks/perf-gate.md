# Runbook: the performance gate

The `PerfGate` stage of `pipelines/azure-pipelines.yml` runs a scenario against Slowshop after every deploy of `main` and fails the pipeline when Slowshop got slower than its thresholds (FR-10, §15.2). This page covers the one-time setup, the fail/pass demo and what to do when the gate breaks for a reason other than performance.

## 1. One-time setup

1. **CI token.** In Breakpoint, open the project with the "Slowshop smoke" scenario → **CI tokens** → name it "Azure DevOps" → **Create**. Copy the token: it is shown only once.
2. **Scenario id.** On the project page, click "Slowshop smoke" in the scenario list. Its id is the last part of the URL (`/scenarios/<id>`), not the project's id from `/projects/<id>`. Check the scenario first: 30 s → 10 VUs, 60 s → 60 VUs, p95 < 500 ms, errors < 1 %, and an empty **Expected status** in its step (ADR-043).
3. **Pipeline variables.** Azure DevOps → Pipelines → the Breakpoint pipeline → Edit → **Variables**:
   - `BreakpointCiToken` = the token, with **Keep this value secret** ticked;
   - `PerfGateScenarioId` = the scenario id (not secret).
   - Optional: `PerfGateMaxP95Regression` = how many percent p95 may be above the scenario's **baseline** run, e.g. `25`. Mark the baseline on a run's page ("Mark as baseline"). Runs on a B1 plan differ by 10 % and more without any change, so a small number makes the gate fail at random.
4. **Agent.** The gate needs the load agent online. `DeployAgent` starts the VM and deploys the agent before the gate runs (see [vm-setup.md](vm-setup.md), "From the pipeline").

Rotating the token: create a new one, update `BreakpointCiToken`, then revoke the old one in the CI tokens tab. Revoking takes effect on the next call.

## 2. Run the gate by hand

From the laptop, against production:

```bash
BREAKPOINT_URL=https://app-breakpoint-pv7002.azurewebsites.net \
BREAKPOINT_CI_TOKEN='bp_…' \
  scripts/perf-gate.sh <scenario-id> "manual $(git rev-parse --short HEAD)"
```

The script starts the run, polls it every 5 s, prints the summary and the report link, and exits with:

| Exit | Meaning |
|---|---|
| 0 | Passed: every threshold held |
| 1 | Failed: a threshold was breached (the `Check:` lines show which), or p95 exceeded the baseline by more than `PERF_GATE_MAX_P95_REGRESSION` percent (the `Baseline:` line) |
| 2 | Inconclusive or error: the run was cancelled, failed or timed out; the start was refused; the token was refused; the API could not be reached |

If it waits longer than the planned duration + 3 min, or the pipeline is cancelled, the script **cancels its run** first, so no load continues without someone watching it.

## 3. The demo: the gate fails on a regression and passes without it

1. Azure DevOps → **Run pipeline** → tick **"Switch on Slowshop's demo regression"** → Run. Deploy writes `Demo__Regression=True` to Slowshop. `GET /api/products` then loads whole entities with their category and runs an extra `COUNT(*)`: the same answer, only slower. `PerfGate` fails with exit 1, and the report link shows where p95 crossed 500 ms.
2. **Run pipeline** again without the box (or push to `main`). Deploy writes `Demo__Regression=False` and the gate passes.

Every deploy writes the setting, so the regression can't stay on by accident.

## 4. When the gate fails for another reason

| Message | Cause | Fix |
|---|---|---|
| `BREAKPOINT_CI_TOKEN is not set`, or `PerfGateScenarioId: command not found` followed by `the scenario id must be a GUID, got ''` | a pipeline variable is missing: Azure DevOps leaves `$(Name)` in the inline script, and bash runs it as a command | set it (§1) |
| `Check: FAIL ErrorRatePercent = 100` and the summary says `100 % of requests failed (mostly HTTP 200)` | a step of the scenario has an **Expected status** other than 200, so every normal answer counts as an error | clear the field (empty = any 2xx/3xx) and save the scenario |
| `the CI token was refused (HTTP 401)` | token revoked or mistyped | create a new one (§1) |
| `HTTP 404: Scenario not found.` | the scenario was deleted, or the token belongs to another project | check the id and the token's project |
| `HTTP 409: Ownership re-check failed: …` | Slowshop no longer serves its verification file | check the `slowshop-verification-token` Key Vault reference (§13.6) and "Verify now" on the target |
| `HTTP 409: … kill switch` | an admin paused all load | switch it off in Admin |
| `HTTP 429: Daily limit reached` | the owner started 20 runs in 24 h (UI and CI count together) | wait, or use another account for experiments |
| `the scenario was edited after its baseline run` | the baseline measured other steps or another load | mark a run of the current scenario as the baseline |
| `no load agent took the run` | the agent is offline | `systemctl status breakpoint-agent` on the VM; Admin → Agents |
| `Status: Failed (AgentLost)` | the agent stopped sending metrics mid-run | `journalctl -u breakpoint-agent` on the VM ([vm-setup.md](vm-setup.md) §6) |

A noisy result (B1 Slowshop varies from day to day, §23): rerun the stage. If it flips between pass and fail without a code change, the threshold sits too close to Slowshop's normal p95. Compare a few runs in the Runs tab before you move it.
