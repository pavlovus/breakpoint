# Load model and accuracy

How Breakpoint generates load and measures it, what that means for reading its numbers, and how the measurement is tested. The design reference is `FULL_CONTEXT.md` §9–§11.

## Closed model

A run is a number of **virtual users** (VUs) over time, given as stages (for example: ramp to 10 VUs over 30 s, then to 60 VUs over 90 s).

- **Each virtual user is a loop:** send the scenario's steps one after another, waiting for each answer (and the optional think time) before the next request.
- **The scheduler** ticks every 100 ms, interpolates the target VU count from the stages, and starts or stops virtual users to match.
- **The rate cap** is a token bucket without burst, shared by all virtual users. Every request reserves the next slot, so no one-second window holds more than cap + 1 requests, even right after an idle phase.

In a closed model the request rate is not fixed. It follows **Little's law**:

```
throughput (req/s) ≈ virtual users / (response time + think time)
```

When the target slows down, every virtual user sends less often, so throughput stops growing even as users are added. That is why "requests per second plateau while virtual users grow" is the signature of **saturation**: the target (or one of its dependencies) can't go faster. The report detects it (a ≥ 30 % rise in VUs with < 5 % more rps) and says so in its sentence.

### Known limitation: coordinated omission

In a closed model, a slow response delays that user's next request: the load generator politely waits for the target. Under trouble it therefore sends fewer requests than real users would, and the latencies it records **understate** what users arriving at a fixed rate would experience. This is called *coordinated omission*.

The report states this in its footer. Closed-model numbers are a lower bound on latency under overload, and an accurate measure below the knee of the curve. When the question is "can we take this much traffic?", use the open model.

## Open model

The stages plan a number of **new users per second** instead of a number of users. Each new user goes through the steps once and leaves. The target can't slow the arrivals down.

- **Arrivals are evenly spaced.** At 20/s one comes every 50 ms; during a ramp the spacing follows the planned rate exactly.
- **At most 200 users are in progress at a time.** When all are busy, arrivals wait for a free one, and none is dropped.
- **Waiting counts as latency.** The first request of a user who had to wait is timed from the **planned** arrival, not from when it was finally sent. That is the correction for coordinated omission. If a user was free, latency runs from the send, so the agent's own timer (about 1 ms) is not blamed on the target. Later steps are always timed from their send.
- **"Virtual users" becomes a result:** the users in progress. It stays flat while the target keeps up and climbs when it doesn't.
- **Load in the report is the planned arrival rate:** "handled up to ~40 new users/s". If more than 5 % of the planned users were not served by the end, the report says how many were.
- **Limits:** new users per second × steps may not exceed 300 requests/s, and the think times between the steps may not by themselves need 200 users.

Which one to choose: the closed model answers "how many people can use it at once?" (an internal tool, a fixed team), the open model "how much traffic can it take?" (a public site).

## What is measured

- **Latency:** from just before the request is sent (open model: see above for users who had to wait) until the whole response body has been read (bodies above 1 MB are cut there and flagged). Timestamps come from `Stopwatch.GetTimestamp()`, in microseconds.
- **Which second a request belongs to:** the second in which it **completed**, counted from the run's start. Every second reports every step, including zero rows, so charts have no gaps.
- **Into the latency histogram:**
  - requests that got an answer;
  - requests that **timed out**, at their timeout, because that is how long the user waited.
- **Counted but not in the histogram:** connection errors. A refused connection takes microseconds and would make p50 look better than it is.
- **Not counted at all:** requests cancelled at the end of a run.
- **Errors:** HTTP errors (by status code), timeouts, connection errors and missing values (see below). An unexpected status counts as an error if the step names the status it expects; otherwise any 2xx or 3xx is a success. Redirects are never followed.

## HTTP/1.1 and HTTP/2

Requests go over HTTP/1.1 unless the scenario turns on HTTP/2.

- **Over HTTP/1.1** each request in progress needs a connection of its own, so a run opens about one per virtual user, like separate visitors.
- **Over HTTP/2** virtual users share connections: each carries many requests at once, up to the limit the target sets (often 100). A run opens far fewer connections, so it says less about the cost of new connections and TLS handshakes.
- **No silent fallback:** if the target answers over HTTP/1.1 although HTTP/2 was asked for, the run stops and says so. HTTP/2 needs an `https` target.

## Values passed between steps

A step can extract values from its response (a JSON path or a header) and later steps can use them as `{{name}}`, for example to log in and then send the token.

- **Values belong to one iteration of one virtual user.** The next iteration starts without them.
- **Latency is not affected:** the values are read after the response time was taken. The agent does spend CPU on parsing, which its saturation check covers.
- **A missing value is an error** of the step that should have delivered it ("responses without an expected value"), even if the status was as expected. The virtual user then starts over: later steps are not sent, because they would only measure the target's error page. The same happens when that step fails in any other way, so later steps can show fewer requests than earlier ones.

## Percentiles: histograms, never averages

Percentiles can't be averaged: the mean of two p95s is not the p95 of the two together. Breakpoint keeps a **latency histogram per second and per step** (`LatencyHistogram`, ADR-033):

- log-linear buckets, exact below 2 ms, ≤ 0.1 % relative error above (3 significant digits), range up to 60 s;
- the agent sends each second's histograms to the control plane;
- every percentile over a longer span (a 10-second window, a step, the whole run) comes from **merging** the histograms and reading the merged one. Merging histograms is exact.

The database stores these per-second histograms, never raw requests (ADR-022). Storage stays bounded no matter how many requests a run sends, and any window can be recomputed exactly.

## Capacity point and verdict

The report splits a run into 10-second windows. A window is **OK** when its p95 (and p99, if set) and its error rate are within the scenario's thresholds.

- **Capacity point:** the highest-load OK window before the first run of ≥ 2 consecutive not-OK windows. One bad window (a spike) doesn't count.
- **Verdict:** `Passed` if the whole run met the thresholds, `Failed` if not. `Inconclusive` if the run didn't complete, or if the agent's own CPU was saturated, because the numbers are then unreliable and the report says so instead of producing them silently.

This is a heuristic based on 10-second windows, and the report says so.

## How accuracy is tested

These tests run in CI and against localhost only:

- **Latency:** against a local server that answers after exactly 100 ms, at 50 virtual users, the measured p50 must be within 100–110 ms (`LoadRunnerTests`).
- **Timeouts:** with a 1 s timeout against a server that answers after 5 s, every request is a timeout, recorded at its waiting time (p50 within 1.0–1.2 s).
- **Open model:** against a server that takes 500 ms, arrivals keep the planned 20/s (± 5 %) and p50 stays within 500–530 ms. With 2 virtual users against a server that takes 200 ms, half of the users have to wait, and the measured latency grows to seconds.
- **Rate cap:** 20 virtual users against an instant endpoint with a cap of 50 req/s: the server never sees more than cap + 1 requests in any one-second window.
- **Statistics:** every statistic has unit tests with known inputs (`Breakpoint.Engine.Tests`): histogram bucketing and merging, percentiles, windows, capacity point (clean pass, early breach, single spike, plateau), saturation, verdicts and the comparison deltas.
- **End to end:** a real agent against a real control plane and a local target, from start to report.
