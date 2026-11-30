# PSI CX Portal: backend

.NET 8 solution. Contract: `React-Frontend/src/types` (JSON uses the frontend ids and camelCase).

| Project | Role |
|---|---|
| `PsiCx.Domain` | Types shared with the frontend contract (ids, roles, Bi, consent) and the JSON setup |
| `PsiCx.Rules` | Pure rules engine, ported from `React-Frontend/src/utils` with the frontend's test cases as vectors |
| `PsiCx.Application` | Use cases and the interfaces for everything external (clock, database, connectors) |
| `PsiCx.Infrastructure` | EF Core, connectors, email/SMS; sample-data adapters first |
| `PsiCx.Api` | ASP.NET Core Web API, `/api/v1`, Swagger in Development |
| `PsiCx.Tests` | xUnit |

Run: `dotnet restore && dotnet test && dotnet run --project src/PsiCx.Api`, then open `/swagger` and `/api/v1/health`.

Rules: the portal never writes into the CRM, Odoo or the call center; every external system sits behind an interface; no feature depends on a specific database engine.

## Running outside Development (30 Nov)

The API will not start outside Development until these are set. Its start-up check lists everything that is missing in one go.
Put the values in the server's configuration: environment variables (`Auth__SessionKey`, ...), user-secrets or the vault. Never put them in `appsettings.json` or the repository.

| Setting | Required | What it is |
|---|---|---|
| `Auth:SessionKey` | yes, 32+ characters | Signs the sign-in tokens |
| `ConnectionStrings:PsiCx` | yes | PostgreSQL (build with `UsePostgres=true`). A throwaway demo can set `Storage:AllowInMemory=true` instead, but its data is lost at every restart |
| `Integrations:HrSurveys:Secret` | yes, 32+ characters | Signs the employee survey links |
| `Integrations:HrSurveys:LinkBase` | yes, https | The portal's address for survey links, e.g. `https://cx.psi-group.ae/s/` |
| `Cors:Origins` | yes, https only | The portal's web address |
| `Integrations:PropX:Secret` | warning only | Until it is set, PropX events are refused |
| `Integrations:ProductApps:{product}:Key` | warning only | Until it is set, the product apps cannot fetch survey questions |

Outside Development the `X-Dev-*` headers, the sample directory and Swagger are off. Exports are checked against each person's export permission in the directory and written to the audit log. That covers the server's own exports and every CSV the browser builds, which the browser asks `POST /api/v1/audit/exported` for first.
