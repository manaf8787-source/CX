# CX Portal: sample users (prototype and development only)

**Date:** 1 December 2026. **Owner:** Manaf Obeidat.
**Source:** `React-Frontend/src/data/users.ts` (`SEED_USERS`) and `Backend/PsiCx/src/PsiCx.Infrastructure/SampleDirectory.cs`. Both hold the same 19 accounts.

From 1 Dec these accounts are no longer listed on the sign-in page. They still exist, so a person who knows an email can still sign in on the review link and on a development backend.

## Passwords

**None of these accounts has a password.**

| Where | How sign-in works today |
|---|---|
| Review link (prototype, no backend) | Type the email and **any** password. The password is not stored or checked. |
| Backend in Development | The email alone is the credential (`DevIdentityVerifier`). |
| Backend in Production (the new domain) | **Nobody can sign in** (`NoIdentityVerifier`). Only an invitation link works. These sample accounts are **not created** in Production. |

Real passwords come with the backend change in `Login-New-Domain-Backend-Spec.md`. Each person then sets their own password from their invitation link. Nobody else ever sees it.

## The 19 accounts

| # | Email | Name on the account | Role | Environment | Status |
|---|---|---|---|---|---|
| 1 | admin@psi.sample | Super admin | Super admin (`admin`) | | Active |
| 2 | admin2@psi.sample | Admin | Admin (`useradmin`) | | Active |
| 3 | reporting.viewer@psi.sample | Reporting viewer | Custom role: Reporting viewer | | Active |
| 4 | cx.manager@psi.sample | CX manager | CX manager (`cxmgr`) | | Active |
| 5 | cx.team@psi.sample | Abeer | CX team (`cxteam`) | | Active |
| 6 | cx.team2@psi.sample | Muhannad | CX team (`cxteam`) | | Active |
| 7 | cx.team3@psi.sample | Dina | CX team (`cxteam`) | | Active |
| 8 | env.manager@psi.sample | Dubai CEO | Environment CEO (`envmgmt`) | Dubai | Active |
| 9 | env.manager.auh@psi.sample | Firas | Environment CEO (`envmgmt`) | Abu Dhabi | Active |
| 10 | env.manager.assets@psi.sample | Niveen | Environment CEO (`envmgmt`) | PSI Assets | Active |
| 11 | env.manager.ai@psi.sample | PSI-AI CEO | Environment CEO (`envmgmt`) | PSI-AI | Active |
| 12 | sales.support@psi.sample | Sales support | Custom role: Sales support | | Active |
| 13 | marketing@psi.sample | Marketing manager | Marketing (`marketing`) | | Active |
| 14 | hr.director@psi.sample | HR director | HR director (`hrmgr`) | | Active |
| 15 | hr.specialist@psi.sample | HR specialist | HR specialist (`hrspec`) | | Active |
| 16 | hr.officer@psi.sample | HR officer | HR officer (`hrofficer`) | | Active |
| 17 | ld@psi.sample | L&D manager | L&D (`ld`) | | Active |
| 18 | audit@psi.sample | Internal Audit and Marketing Lead | Internal Audit and Marketing Lead (`auditmkt`) | | Active |
| 19 | aftersales.lead@psi.sample | After-Sales team lead | After-Sales team lead (`aslead`) | | Invited (sample invitation code `inv-sample-aslead`) |

Super admin and CX manager can export. All names and emails are sample data; `psi.sample` is not a real domain.
