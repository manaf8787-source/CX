# Running the PSI CX backend with a real database (PostgreSQL)

## 1. Tools to install (once)
- .NET 8 SDK (check: `dotnet --version` shows 8.x)
- PostgreSQL 16 (or use the database you already have in the terminal, if it is PostgreSQL)
- Node 22 (you already have it for the portal)

## 2. Create the database
```
psql -U postgres -c "CREATE DATABASE psicx"
```
You do not need to create tables: the API creates them on first start (`db/schema.sql` is the same script, for reading).

## 3. Give the API the connection (not in git)
From `src/PsiCx.Api`:
```
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:PsiCx" "Host=localhost;Port=5432;Database=psicx;Username=postgres;Password=YOUR_PASSWORD"
dotnet user-secrets set "Auth:SessionKey" "any-random-text-of-at-least-32-characters"
dotnet user-secrets set "Integrations:PropX:Secret" "the-secret-agreed-with-PropX"   # optional: without it the PropX webhook refuses every event
```
Without `ConnectionStrings:PsiCx` the API keeps everything in memory (data is lost on restart).

## 4. Run
```
dotnet restore
dotnet run --project src/PsiCx.Api --launch-profile http     # http://localhost:5209
dotnet test                                                  # the real xunit project
```
Swagger (Development): http://localhost:5209/swagger

## 5. Connect the portal
In `React-Frontend` create `.env.local` with `VITE_API_URL=http://localhost:5209`, then `npm run dev`.
Sign in on the portal's own sign-in page with a work email from the directory (Development only: no password is checked yet),
for example `cx.manager@psi.sample`. Every screen then reads and saves the database (details: `React-Frontend/src/api/README.md`).

## 6. Empty database, or the sample data?
A new database is empty: the screens show nothing until real data arrives (only the settings and reference lists start from their
decided defaults). To see the portal as it looks on the sample data, fill the database once, with the API running, from `React-Frontend`:
```
PSICX_SEED=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest seed
```
To start clean again: `psql -U postgres -c "DROP DATABASE psicx" -c "CREATE DATABASE psicx"` (this deletes everything in it).

## If something fails
Paste the first error line. Likely causes: wrong password in the connection string; port 5432 busy; `dotnet restore` blocked by a proxy.
