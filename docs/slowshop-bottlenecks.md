# Slowshop: the bottlenecks, how telemetry shows them, and the fixes

Slowshop (`src/Slowshop.Api`, FR-13) is the demo target: a small shop API with **deliberate** performance problems, its own Azure SQL database (`slowshop`, 50 categories, 10 000 products) and its own App Insights (`appi-slowshop-prod`). Each section below covers one problem:

- what a Breakpoint run against the endpoint shows;
- what the target's telemetry shows;
- the root cause;
- the fix.

The fixes are written out here, not applied. The point of the app is to have something real to find.

How to look:

- **Breakpoint** gives the outside view: the report's sentence and capacity point, the latency and rps charts, and the per-step table.
- **The target's telemetry** gives the inside view. The report's **Open target telemetry** link (F-14) opens `appi-slowshop-prod` Logs for the run's time window. `docs/kql/slow-dependencies.kql` and `docs/kql/requests-during-run.kql` go deeper.

## Telemetry under load: sampling

A load test sends hundreds of requests per second, and the Log Analytics workspace has a 0.1 GB/day cap. Slowshop therefore uses **rate-limited sampling** (`Telemetry:TracesPerSecond`, default 5, in `Program.cs`): App Insights keeps about 5 operations per second, whatever the load.

- **Whole operations** are kept or dropped: a request is stored together with its SQL calls. Per-request ratios, such as SQL calls per request, stay correct.
- **Every stored row carries `itemCount`**, the number of calls it stands for. Count with `sum(itemCount)`, never `count()`. Percentiles of `duration` come from the sample and are fine for diagnosis.
- **Breakpoint's own numbers are not sampled**: the agent measures every request (histograms, §11). Use the report for "how slow" and the telemetry for "why".

## 1. `GET /api/products?page=`: the healthy baseline

**Code:** paging on the clustered primary key, `AsNoTracking`, a projection of four small columns. One SQL query per request.

**Breakpoint:** flat p95 as virtual users grow; rps grows with users until the plan's CPU is the limit, or until the platform's 300 req/s cap, which the report then names instead of claiming saturation. This is the "Slowshop smoke" scenario the CI gate runs (p95 < 500 ms, errors < 1 %).

**Telemetry:** `slow-dependencies.kql` block 2 shows `sqlCallsPerRequest` = 1 and the SQL time a small part of the request.

## 2. `Demo__Regression=true`: the regression the CI gate catches

**Code** (`ProductsController.List`, regression branch): the same response, built the way a plausible "small refactoring" would build it:

- `CountAsync()` for an `X-Total-Count` header: a second query on every request;
- `Include(p => p.Category)` and whole entities: the long `Description` column travels for nothing, plus a join;
- tracking on: the change tracker does work that is never used.

**Breakpoint:** the same scenario, the same response, but a higher p95 under the gate's load. The gate fails the pipeline (FR-10 AC5). On the comparison page (F-13), the run against its baseline shows `GET /api/products` worse by far more than 10 %.

**Telemetry:** `sqlCallsPerRequest` goes from 1 to 2, the SQL time per request grows, and so does the payload read from the database.

**Fix:** the healthy branch. If the total count is really needed, cache it or return it from a separate endpoint, never per page.

**Demo:** queue the pipeline with **`slowshopRegression`** checked → the gate fails. Run it again without the checkbox → it passes (ADR-038). Every deploy writes the setting, so it can't stay on by accident.

## 3. `GET /api/products/search?q=`: a scan on every call (DB-bound)

**Code:** `WHERE Description LIKE '%q%' ORDER BY Name`, then the top 20. `Description` (`nvarchar(2000)`) and `Name` have no index.

**Root cause:**

- A leading wildcard can't use a B-tree index, so every call reads all 10 000 descriptions, about 4 million characters (≈ 8 MB as `nvarchar`).
- The `ORDER BY Name` sort has no index to read the order from, so it is a sort too.
- The cost is per call, so it grows linearly with the request rate until the database's CPU (serverless, 2 vCores max) saturates.

**Breakpoint:** the textbook capacity curve:

- p95 stays acceptable at low load, then bends upward;
- rps stops growing while virtual users keep growing;
- the report says so in its saturation hint ("Throughput plateaued at ~… req/s from ~… virtual users: the target (or one of its dependencies) is saturated."), and the capacity point marks the last load level that met the thresholds.

**Telemetry:**

- In `requests-during-run.kql` block 2, `p95SqlMs` is almost all of `p95Ms`: the time is spent inside SQL.
- In `slow-dependencies.kql` block 1, the search endpoint tops `totalSeconds` with **one** call per request: slow, not chatty.

**Fix, by cost:**

1. **Full-text index** on `Description` (Azure SQL supports it), queried with `EF.Functions.Contains(p.Description, q)` or `FreeText`. This changes the meaning from "substring" to "word or prefix" search, which is what a product search wants anyway.
2. An index on `Name` (or on the column used for ordering) so the top 20 doesn't need a full sort.
3. Beyond one database: a search service (Azure AI Search) fed from the catalog.

Caching won't help here: each query string is different.

## 4. `GET /api/categories/with-products`: N+1 queries (chatty)

**Code:** one query for the 50 categories, then **one query per category** for its top 5 products. That makes 51 round trips per request.

**Root cause:**

- Each query is fast, but the request pays 51 network round trips to the database, one after another.
- Under load, the requests hold pooled connections for 51 queries each, so they also wait for connections.

**Breakpoint:**

- high latency already at low load (it's the sum of 51 round trips);
- rps that saturates early;
- a per-step table where this step is the slowest by far while each of its queries is cheap.

**Telemetry:**

- In `slow-dependencies.kql` block 2, `sqlCallsPerRequest` ≈ 51. That is the N+1 signature.
- In the end-to-end transaction view of any sampled request (or `trace-by-id.kql`), 51 short SQL bars sit one after another under one request.

**Fix:** one query. EF Core translates a filtered `Take` inside a projection into a single statement with `ROW_NUMBER() OVER (PARTITION BY …)`:

```csharp
return await db.Categories.AsNoTracking()
    .OrderBy(c => c.Id)
    .Select(c => new CategoryWithProducts(c.Id, c.Name,
        c.Products.OrderBy(p => p.Id).Take(ProductsPerCategory)
            .Select(p => new ProductListItem(p.Id, p.Name, p.Price, p.CategoryId))
            .ToList()))
    .ToListAsync(cancellationToken);
```

After the fix, `sqlCallsPerRequest` is 1 and the latency drops by roughly the 50 round trips.

## 5. `GET /api/report`: sync-over-async (thread-pool starvation)

**Code:** three database calls with `.Result`, each blocking a thread-pool thread until SQL answers.

**Root cause:**

- Every request in flight holds a thread for its whole duration, doing nothing.
- When requests arrive faster than they finish, the pool runs out of threads. New requests, including other endpoints, then queue for a thread.
- The pool adds threads slowly (about one or two per second), so latency grows **non-linearly** while CPU stays low.
- It looks like "the server is slow" but nothing is busy.

**Breakpoint:**

- fine at a handful of virtual users, then a sudden cliff: p95 and p99 jump within seconds as users grow;
- rps flat or falling;
- other steps of the same scenario get slower too (they share the pool), which tells this apart from a slow query.

**Telemetry:**

- In `requests-during-run.kql` block 2, `p95OutsideSqlMs` grows while `p95SqlMs` stays flat. The requests are waiting, not working.
- App Service CPU stays moderate during the cliff.
- On a machine you control, `dotnet-counters monitor -n Slowshop.Api System.Runtime` shows `ThreadPool Queue Length` climbing and `ThreadPool Thread Count` creeping up.

**Fix:** `await` all the way (`await db.Products.CountAsync(cancellationToken)` and so on, with an `async Task<ActionResult<…>>` action). Raising the thread-pool minimum hides the symptom and is not a fix.

## 6. `POST /api/orders`: a write path, for contrast

**Code:** read the prices of the ordered products, insert the order and its lines in one `SaveChanges` (one transaction). It's correct and not deliberately slow. Use it in scenarios that mix reads and writes, where it shows how writes behave when the database is busy with searches.

## Measured in production

Fill in from real runs: report links (share links, F-15) and the telemetry that explained them. Numbers that were not measured don't go here.

| Endpoint | Capacity point (VUs / rps) | p95 at capacity | SQL calls per request | Report | Notes |
|---|---|---|---|---|---|
| `/api/products` (healthy) | | | | | |
| `/api/products` (regression) | | | | | |
| `/api/products/search` | | | | | |
| `/api/categories/with-products` | | | | | |
| `/api/report` | | | | | |
