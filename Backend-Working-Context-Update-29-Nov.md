# Backend Working Context: update of 29 Nov (afternoon)

Addendum to `Backend-Working-Context.md` (read that first). Owner: Manaf Obeidat.

## 0e. Update 29 Nov (15:20): custom roles on the server

- The custom roles now live on `/custom-roles`, which is also what the server checks pages against. They are no longer kept in the `store-customroles` collection, and `psicx.customRoles` was removed from `SHARED_KEYS`.
- New endpoint `GET /custom-roles/mine` returns `{role}`, the signed-in person's own role (null for built-in roles). A custom-role user reads only their own role.
- `GET /custom-roles` is now open to whoever reads the user list, so the CX manager sees role names `[Proposed]`. Changing roles stays with the Super admin and the Admin.
- `POST /custom-roles` accepts an optional `id` (`cr-…`). The id is kept and refused if it is already taken. It is used for the move and for creating a role during an invitation.
- Frontend: save and delete call the server one at a time, and the server's answer replaces the role. An invitation waits for the role it uses (`customRolesSettled`).
- migrate-fixes now also moves the collection's roles to the server as the Super admin, keeping their ids.
- 382 backend tests pass. New live test: `custom-roles.integration.test.ts`. Applied to the owner's machine as cx-pkg11.

## 0d. Update 29 Nov (15:00): HR officer, mystery shopper HR path, screens moving to their engines

**HR officer role (`hrofficer`, owner 29 Nov).**
- Pages: `/inbox` and `/actions/shopper-cases` only.
- The server limits what this role can read to shopper-cases, store-shoppercases, store-shopperworkflow, rules-config and glossary-terms. It can write the two shopper-case collections only.
- Sample user `hr.officer@psi.sample`; on the owner's database it was created by invitation.
- `[Proposed]`: the HR officer sees agent names. Every HR officer sees every referral (no round robin).

**Mystery shopper HR path.**
- An approved "HR referral" action is routed to HR. So is any action the owner escalates with the decide dialog's "Escalate to HR (attitude or conduct)" box.
- Routed actions get `hr: {status, at, by, doneAt, escalated}`, and the case becomes a conduct case.
- The HR officer's inbox gets a row per open referral. The HR officer marks it done; a comment is required, enforced in the data layer too.
- HR team performance, Conduct cases tab: a "HR referrals from mystery shopper cases" section with tiles (with the HR officer, late, done, average days) and a table.
- Evidence chips open a viewer for everyone on the case. The checklist form renders from the visit. Recordings, photos and chats open from `url` when a case carries one; sample cases have none, and the viewer says so. Real files wait for file storage (CTO).
- Every step writes an audit line through `POST /audit/action` (`[Proposed]`: the browser names the step, the server stamps who and when): evidence checked or sent back, each decision with any referral or escalation, HR closed, L&D planned, case closed, evidence opened.
- Open question to the owner: the "By specialist" table still assigns conduct cases to "HR specialist 1".

**Corrective actions and investigations moved to the fix engine.**
- Each screen button calls its endpoint, and the engine's answer replaces the record in `mock.MOCK_CORRECTIVE_ACTIONS` / `MOCK_INVESTIGATIONS` (`api/fixes.ts`). They are no longer saved as collections.
- Added to the backend:
  - `POST /investigations` and `POST /investigations/{id}/return`. When the pattern has no fix, Agent 5 proposes one (training gap, L&D manager).
  - `investigate-first` now opens 5 interviews and keeps the reason.
  - `ProposeFix` takes `FromInsight` (one fix per suggestion) and `ProposedBy`.
  - `POST /fixes/import`: one time, CX manager or Super admin, empty engine only `[Proposed]`.
  - The wire name of `DueAt` is now `dueDate`.
  - Investigation kind `mystery_shopper_check`, plus the scenario, lookFor, resultSummary, proposedFixId and envId fields.
  - Counters are bumped after an import (`IDocs.BumpAsync`).
  - L&D reads only training gaps on the server. Before this, only the screen filtered them.
- On the owner's machine, migrate-fixes moved 9 fixes and 7 investigations. CA-212 is `ca-auh-12`: the display number is the id's trailing number + 200.

**Settings moved to versioned settings.**
- `rules-config` → `rules`, `matrix` → `escalation_matrix`, `mapping` → `crm_mapping`. Same shapes; `SETTING_OF` in `api/collections.ts`.
- The server checks who may edit (rules: CX manager; matrix and mapping: CX manager and Internal Audit and Marketing Lead) and validates the rules.
- The fix engine now takes due dates from the CX manager's matrix. Before, it always used the 14-day fallback.
- The migrate-fixes script also turns the collection copies into version 1 of each setting.

**Tests.** 369 backend tests pass in the sandbox (370 on the owner's WSL). Live API tests: seed, api, collections, app smoke, hr-referral, fixes and settings integration, all passing. No new frontend unit-test failures; the failing ones failed before these changes.

**Next:** mystery shopper to `/ms`, then surveys/VoC, gifts and AI call outcomes; then scheduled jobs (60-day check, reminders, escalations), daily brief, close-the-loop list, weekly sample, public mentions 48 h, in-app notifications.

## 0c. Update 29 Nov (13:00): whole portal on the database

**Verified on the owner's machine (WSL Ubuntu 24.04, .NET 8, PostgreSQL 16):** build OK, the API runs on Postgres and creates its tables on first start, sign-in, a tampered token gets 401, sign-out. The Super admin gets 403 on CX content by design: the Super admin runs the user directory only. The WSL copy is `/root/PsiCx`; copy it again after changes. The source of truth is the Windows folder (git, auto-save, GitHub Actions).

**Collections.** `/api/v1/collections` (GET all readable, GET one, PUT with `expectedVersion`), table `psi_collections`. `CollectionAccess.cs` holds the fixed list: data collections (the frontend's `MOCK_X_Y` becomes `x-y`) and shared stores (`psicx.key` becomes `store-key`). Who may read and write `[Proposed]`.

**Frontend, when VITE_API_URL is set:**
- `main.tsx` loads everything before the app starts (`api/collections.ts`).
- A `MutationCache` hook sends every changed collection.
- `services/mockStore.ts` fills `mock` from the database and the engines.
- The shared stores use `sharedStorage`.
- Login, session and role come from the backend.
- Users mutations go to `/users`.
- Unit tests always run in sample mode. Live API tests run with `--mode apitest`.

**External:** the AI provider (agents, assistant STT/TTS), BrightCall, CRM ×4, Meta, social, SMS (Mohammed Abdullah), Odoo, DNCR, campaign platform, Entra ID, and file storage with virus scan. Full mapping in `CX-Portal-Backend-Integration-Report.html`.

## 0b. Update 29 Nov (midday): database layer, sign-in

**Storage.** One generic document-table design: `psi_*` tables `(id, grp, seq, data jsonb, updated_at)` behind `IDocs` (`PgDocs`, `MemoryDocs` for tests). Ids come from `psi_counters`; concurrency is optimistic; the schema is `db/schema.sql`, applied at startup.
**Sign-in.** HMAC session tokens, `/api/v1/auth/*`, and an `IIdentityVerifier` seam (email in Development, Entra ID later). `[Proposed]`: token lifetime and the storage and auth design.
**Owner's machine.** Smart App Control blocks `dotnet test` on Windows, so tests run in WSL or GitHub Actions.
