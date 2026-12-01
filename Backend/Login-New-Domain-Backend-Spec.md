# Sign-in for the new domain (backend specification)

**Owner:** Manaf Obeidat. **Date:** 1 December 2026. **Status:** frontend done (device folder `React-Frontend`); backend to build before the portal moves to the new domain.

## 1. Why

Today, on the backend:
- **Production** uses `NoIdentityVerifier`: **nobody can sign in**, only an invitation link works.
- **Development** uses `DevIdentityVerifier`: the email alone signs you in, with no password.
- The 19 sample accounts (`SampleDirectory.SeedAsync`) are created in Development only. There is no way to create the first Super admin in Production.

So on the new domain nobody could get in. Owner decision (1 Dec): sign-in with **email and password** `[Proposed: until Entra ID SSO is connected]`, the sample accounts **hidden from the sign-in page**, and **no sample accounts on the new domain**. The list of sample accounts is in `CX-Portal-Sample-Users.md`.

## 2. Frontend (already changed)

| File | Change |
|---|---|
| `src/pages/Login.tsx` | The "Sample accounts for the demo" list is removed. The "password is not checked" note shows only in the prototype (no backend). Sign-in sends email + password; accepting an invitation sends the chosen password. |
| `src/api/auth.ts` | `signInWith(email, password)` posts `{ credential: email, email, password }` to `/auth/sign-in`. `acceptInvitation(code, name, password)` posts `{ code, name, password }` to `/auth/accept`. `credential` is kept so the current Development backend still works. |
| `src/pages/Login.test.tsx` | Checks that no sample account or `@psi.sample` email shows on the page. |

The invitation form already asks for a password (at least 8 characters, typed twice).

## 3. Backend changes

### 3.1 Password on the user
- New column `password_hash text null` on the users table (Postgres and in-memory store). Never returned by any endpoint, never written to the audit log or to logs.
- Hash with ASP.NET Core `PasswordHasher<PortalUser>` (PBKDF2) or Argon2id `[Proposed]`.

### 3.2 `POST /api/v1/auth/accept` `{ code, name?, password }`
- `password` required, 8 to 128 characters; refuse (400) "Use at least 8 characters." otherwise `[Proposed: no other complexity rule]`.
- Store the hash, activate the user, give the session (as now). The invitation code works once.

### 3.3 `POST /api/v1/auth/sign-in` `{ email, password }` (and `credential`)
- New `PasswordIdentityVerifier`: finds the user by email (case-insensitive, trimmed), checks the hash. Same 401 "Sign-in did not work." for unknown email, wrong password, not active or no password set, so the page never tells who is in the directory.
- **Lockout:** 5 failed attempts for one email in 15 minutes lock that email for 15 minutes `[Proposed]`. Also rate-limit by IP (e.g. 20 per minute).
- Every failed attempt writes an audit line kind `SignInFailed` (email only, never the password).
- Registration in `Program.cs`: Production uses `PasswordIdentityVerifier`. Development keeps `DevIdentityVerifier` (email alone) unless `Auth:RequirePassword=true`, so the live API tests keep working.
- Later, Entra ID SSO is another `IIdentityVerifier`; nothing else changes.

### 3.4 Forgotten password
- No self-service reset `[Proposed]`. The Super admin or Admin presses **Send a new invitation** on the user (existing re-invite); accepting it sets a new password and signs out the person's other sessions.

### 3.5 Sample accounts
- `SampleDirectory.SeedAsync` stays **Development only** (as now). Add a start-up check: in Production, refuse to start if any user email ends with `@psi.sample` (protects against a copied dev database).
- The sample invitation code `inv-sample-aslead` exists in Development only.

### 3.6 First Super admin on the new domain
- Config `Auth:BootstrapAdminEmail`. On start, if the directory has **no** Super admin, create that person as Super admin with status `invited` and write the one-time invitation link to the server log (once). The person opens it and sets their own password. Ignored once a Super admin exists.
- Add `Auth:BootstrapAdminEmail` to `StartupChecks` (warning in Production when the directory is empty and it is not set).

### 3.7 New domain settings
- `Cors:Origins` = the new domain (https only, as now).
- `Integrations:HrSurveys:LinkBase` and any invitation link base = the new domain.
- Session cookie or token: unchanged.

## 4. Acceptance
1. In Production, the sign-in page shows no sample accounts, and `@psi.sample` users do not exist.
2. A new user accepts an invitation with a password of 8+ characters, then signs in with email + password.
3. Wrong password, unknown email and deactivated user all get the same 401 text.
4. The 6th wrong password within 15 minutes is refused even with the right password, until the lock ends.
5. The password and its hash never appear in an API answer, the audit log or the server log.
6. An empty Production database with `Auth:BootstrapAdminEmail` set gives one invitation link for that Super admin; a second start gives none.
7. Development: the live API tests still pass (email-only sign-in).
8. A re-invite lets the person set a new password; the old password stops working.
