# Talking to the backend

Put `VITE_API_URL=http://localhost:5209` in `.env.local` and restart `npm run dev`. Without it the portal runs on its sample data, as before.
Unit tests (`npm test`) always run on the sample data, whatever `.env.local` says.

## How the portal uses the backend (29 Nov)

| What | Where it comes from with the backend on |
|---|---|
| Sign-in | `POST /auth/sign-in` (the email in development; the company sign-in later). The page reloads after sign-in so everything loads for that person. |
| Who you are, your role | `GET /auth/me`. The role is the account's, never one kept in the browser. |
| User directory | `GET /users`, and every change (invite, role, export, mystery shopper access, deactivate) goes to `/users/...`. |
| Signals | The signal engine, `GET /signals`. Patterns are worked out from them in the browser, as before. |
| Everything else the screens show | `GET /collections` once when the portal opens; each change is sent back with `PUT /collections/{name}`. |
| The small shared stores (gifts, reply library, product routing...) | Same collections, named `store-...` (`api/sharedStorage.ts`). |
| Audit log | The server writes its own entries; the browser reports page views and exports. The Super admin reads `GET /audit`. |

Files: `collections.ts` (load once, save what changed), `sharedStorage.ts` (the stores), `services/mockStore.ts` (the screens' data:
sample data without the backend, the database copy with it), `main.tsx` (loads before the app starts, saves after every change).

An empty database gives empty screens, except the settings and reference lists the portal needs to work (rules, matrix, CRM mapping,
question sets, AI access matrix, glossary, feed list, survey moments), which start from their decided defaults until someone saves them.

## Fill an empty database with the sample data (once)

Start the API, then:

```
PSICX_SEED=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest seed
```

It saves the 40 sample collections (as the CX manager; the HR pool as the HR director) and sends the 58 sample signals through the signal engine.
Skip it to start clean.

## Tests against a running backend

```
PSICX_API=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest
```

`api.integration` (sign-in, reads), `collections.integration` (load, save, version, conflict, HR kept from CX), `app.smoke` (the whole portal
opens on the database and a change is saved; run it after the seed).

## Not on their engines yet

The backend has engines for corrective actions, investigations, surveys, gifts, mystery shopper, AI calls and HR with their own endpoints.
The screens still keep those as collections (the same data, saved whole) because their screen logic and the engines' rules must be matched
one by one first. Moving a screen to its engine means: read its endpoint instead of the collection, and send each button to its endpoint.

`fetchMsChecklists / fetchMsScenarios / fetchMsAssignments` use the older `MsChecklist` shape; the backend's `/ms/*` follows the newer
builder contract in `src/data/msBuilder.ts`. Move them when the builder screens read from `msBuilder` types.
