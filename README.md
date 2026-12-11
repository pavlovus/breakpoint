# Breakpoint

Find where your web app breaks before your users do: a small load- and performance-testing platform
for applications you own, built on .NET 10, React and Azure.

> Work in progress (December 2026). The full README (architecture, safety design, demo) arrives with milestone M5.
> Test only systems you own or are authorized to test.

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
#    are created at startup with this password. Registration is closed; admins create other users.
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
```

## License

MIT — see [LICENSE](LICENSE).
