# Talking to the backend

Set `VITE_API_URL` (for example `http://localhost:5080`) in `.env.local` and restart `npm run dev`. Without it the portal runs on its sample data, as before.

Wired so far (read side): signals, patterns, corrective actions, investigations (`services/queries.ts`, one `if (apiEnabled)` line each).
Sign-in helpers (`auth.ts`) are ready; the Login page still uses the sample directory until the sign-in decision (SSO) is made.

Test against a running backend:
`PSICX_API=1 VITE_API_URL=http://localhost:5080 npx vitest run -c vitest.api.config.ts`

## Not wired on purpose
`fetchMsChecklists / fetchMsScenarios / fetchMsAssignments` return the older `MsChecklist` shape (`name: Bi`, `items`).
The backend (`/ms/*`) follows the newer builder contract in `src/data/msBuilder.ts` (`nameEn/nameAr`, `questions`).
Wire them when the builder screens read from `msBuilder` types, not before.
