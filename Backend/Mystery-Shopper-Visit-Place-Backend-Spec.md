# Mystery shopper: where the visit happens, and who proposes the actions (backend specification)

**Owner:** Manaf Obeidat (Delivery & CX Manager). **Decided:** 30 November 2026. **Status:** frontend built on sample data (device folder `React-Frontend`); backend to build.
**Closes:** the open item "mystery shopper visit-assignment fields" in `Backend-Build-Notes-2026-11-30.md` ("Still open") and in `Backend-Working-Context-Update-2026-11-29.md` (0g, "needs a decision before building").
**Extends:** `Mystery-Shopper-Builder-Backend-Spec.md` and `PSI-CX-Mystery-Shopper-Workflow-Backend-Spec.md`.

> This is **not an integration**. Nothing waits on the CRM, Odoo or any other system. The list of branches is kept in the portal by the CX manager. Once this spec is built, mystery shopper distribution, the shopper's tasks and the cases opened by a visit can all move to the server, and the item comes off the "waiting on others" list.

## 1. What was decided (owner, 30 Nov)

1. **Every visit carries where it happens:**
   - `envId`: the environment (Dubai, Abu Dhabi, PSI Assets, PSI-AI). Required.
   - `product`: the product being tested (`re` or `af` for now). Required. The screen defaults it to the checklist's product.
   - `branchId`: the branch or gallery. **Required when the checklist's channel is in person** (`branch`, `viewing`). Optional for phone, WhatsApp, email, digital and app visits.
2. **The list of branches and galleries is kept in the portal** by the CX manager (new setting `ms_branches`). Not read from the CRM.
3. **Who proposes a case's actions** is a setting of the mystery shopper workflow, `actionsProposedBy`:
   - `agent` (default): the AI agent drafts the actions from the failed items; the CX team checks and edits them during the CX review, before the case reaches its owner.
   - `cx_team`: the CX team writes the actions.
   - Either way the owner decides each action (unchanged).

## 2. Frontend (contract files)

| File | What changed |
|---|---|
| `src/types/reference.ts` | `MsAssignment` gains `envId?`, `branchId?`, `product?` |
| `src/data/msBranches.ts` (new) | `MsBranch` shape, sample list, `validateBranch`, `validateVisitPlace`, `needsBranch`; store key `psicx.msBranches` |
| `src/data/msBranches.test.ts` (new) | The validation rules below (4 tests) |
| `src/components/mysteryShopper/BranchesCard.tsx` (new) | Settings → Mystery shopper → Distribution: "Branches and galleries" (CX manager edits, CX side reads) |
| `src/pages/settings/MysteryShopper.tsx` | Distribution form: Environment, Branch or gallery, Product; Send is blocked until the place is valid. Results table: new "Where" column |
| `src/services/queries.ts` | `sendMsAssignments` passes `envId`, `branchId`, `product` |
| `src/services/mockData.ts` | The 6 sample visits carry a place |
| `src/data/shopperWorkflow.ts` | `actionsProposedBy: 'agent' \| 'cx_team'`, default `agent` |
| `src/pages/settings/ShopperWorkflowSettings.tsx` | New switch "The AI agent drafts the actions; the CX team checks and edits them" |
| `src/pages/actions/ShopperCases.tsx` | Under "Proposed actions": "Drafted by the AI agent, checked by the CX team." or "Written by the CX team." |
| `src/api/sharedStorage.ts` | `psicx.msBranches` added to `SHARED_KEYS` |
| `src/api/collections.ts` | `SETTING_OF['store-msbranches'] = 'ms_branches'` |

Frontend checks: tsc clean; 1,250 unit tests pass.

## 3. New setting `ms_branches`

Versioned setting, same machinery as `shopper_workflow` (history, validator, audit).

**Value:** a list of

| Field | Type | Notes |
|---|---|---|
| `id` | string | `^[A-Za-z0-9-]{3,80}$`, unique. The screen makes `br-{envId}-{base36 time}` |
| `envId` | `dub` \| `auh` \| `ast` \| `ai` | Required |
| `name` | `{en, ar}` | At least one language; the screen fills the other with the same text |
| `kind` | `gallery` \| `branch` \| `office` \| `line` | `line` = a call or WhatsApp line |
| `active` | bool | |

**Who edits:** the CX manager. **Who reads:** the CX side and anyone with mystery shopper access (the distribution form needs it). Shoppers do not read the list.

**Validator (refuse the save with 400 and the reason):**

- an id appears twice;
- a name is empty in both languages;
- two rows in the same environment have the same name (compare the English name, or the Arabic if no English, trimmed, case-insensitive);
- `envId` or `kind` is not one of the values above;
- **a row was removed.** A branch is never deleted, only switched off (`active: false`), so past visits and cases keep their place. Compare with the previous version by id.

**Default:** until the first save, the server returns the code defaults (same rule as the other settings in cx-pkg27). The sample names in `DEFAULT_BRANCHES` are placeholders `[Proposed]`; the CX manager replaces them with the real list.

**Backend wiring:** add `store-msbranches` to the fixed list in `CollectionAccess.cs` / settings map, the same way `store-shopperworkflow` → `shopper_workflow` was done in cx-pkg28.

**Audit:** the screen writes "Mystery shopper: branch added (name, environment)" and "branch switched on/off". With the backend on, the server writes these from the version diff, and the screen stops writing its own (one line per step, as with the checklists).

## 4. Visit assignment: new fields

### 4.1 Domain

`PsiCx.Domain/MysteryShopperBuilder.cs`, record `MsAssignment` — add:

```csharp
string EnvId, string Product, string? BranchId
```

`MsDistribute` (in `MysteryShopperDelivery.cs`) — add the same three:

```csharp
public sealed record MsDistribute(string ChecklistId, string? ScenarioId, string ShopperId, DateTimeOffset DueAt, MsDelivery Delivery,
    string EnvId, string Product, string? BranchId);
```

Table: add `env_id text not null`, `product text not null`, `branch_id text null` to the assignments table (Postgres store and in-memory store). Index on `env_id`.

### 4.2 Rules in `DistributeAsync` (400 `Failure.Invalid` with the message)

| Check | Message |
|---|---|
| `EnvId` missing or unknown | "Choose the environment of the visit." |
| `Product` missing or not a live product | "Choose the product being tested." |
| Checklist channel is `branch` or `viewing` and `BranchId` is empty | "A visit in person needs its branch or gallery." |
| `BranchId` not in `ms_branches` | "No such branch." |
| Branch is switched off | "This branch is switched off." |
| Branch's `envId` ≠ `EnvId` | "The branch is in another environment." |

`Product` defaults to the checklist's product when the client does not send it. The audit line of the send adds the place, for example: "Sent a Mystery shopper task (wa_link) from 'Branch walk-in' version 2 · Abu Dhabi · Al Reem Island gallery".

### 4.3 API (wire names, camelCase)

- `POST /api/v1/ms/assignments` body adds `envId`, `product`, `branchId?`.
- `GET /ms/assignments`, `GET /ms/assignments/{id}` return the three fields, plus `branchName {en, ar}` resolved from `ms_branches` (also for a switched-off branch).
- `GET /ms/assignments?envId=` filter `[Proposed]`.
- **Environment manager:** sees only the visits of their environment (same rule as the cases).
- **Shopper (`/ms/my-tasks`, `/ms/t/{token}`):** shows the branch name and the environment name as the target area (the shopper needs to know where to go). Never the score or the critical flag (unchanged).

### 4.4 Migration of existing rows

migrate-fixes moves `ms-assignments` rows to `/ms/assignments` keeping their ids:

- rows with `envId` / `product` / `branchId` keep them;
- a row without `product` takes the checklist's product;
- a row without `envId` is moved with `env_id = ''` and listed in the migration report for the CX manager to fix `[Proposed]` (the six sample rows all have a place).

## 5. Opening the case from the visit

On submit (`SubmitByTokenAsync` / `SubmitMineAsync`), when the severity is `critical` (or a critical question failed):

1. Create the case in `ShopperCaseService` (`/ms/cases`, table `psi_shopper_cases`) with:
   - `assignmentId`, `envId` and `environment` (short label) from the visit, `product` from the visit;
   - `visit.where` = the branch name, or the channel line when there is no branch;
   - `ownerTitle` from `shopper_workflow.ownerByEnv[envId]`;
   - clocks from `shopper_workflow.clocks.critical` (`caseDue`);
   - `status = open` when `cxReviewRequired`, otherwise straight to the owner (unchanged rules).
2. **Proposed actions** by `shopper_workflow.actionsProposedBy`:
   - `agent`: the AI agent drafts the actions from the failed questions (kind, text, why). They are stored with `proposedBy: "agent"`. During the CX review the CX team may edit, add or remove actions; each edit sets `editedBy` and writes an audit line. The case does not reach its owner until the CX manager's review is done (when `cxReviewRequired`). If `cxReviewRequired` is off, a CX team member must still confirm the drafted actions before the owner sees them `[Proposed]`.
   - `cx_team`: the case opens with no actions. The CX team adds them (`proposedBy: "cx_team"`) before the review / hand-over. The CX manager's review is refused while the case has no action.
3. One case per visit: a second submit (or a replay) does not open a second case (idempotent on `assignmentId`).
4. Medium and low severity open no case (unchanged: medium becomes a signal, low is an L&D statistic).

New endpoints for the actions during review (CX side only, case still with CX):

- `POST /ms/cases/{id}/actions` `{kind, text {en, ar}, why?}` → adds an action;
- `PUT /ms/cases/{id}/actions/{n}` → edits text, kind or why;
- `DELETE /ms/cases/{id}/actions/{n}` → removes an action not yet decided.

All refused (409) once the case is with its owner.

## 6. Setting `shopper_workflow`: new field

| Field | Type | Default | Who edits |
|---|---|---|---|
| `actionsProposedBy` | `agent` \| `cx_team` | `agent` | CX manager |

Validator: refuse any other value. A saved version without the field reads as `agent`. The audit line is the screen's text, for example "Actions proposed by: CX team".

## 7. Acceptance

1. Distribute a branch-channel checklist without a branch → 400 "A visit in person needs its branch or gallery."
2. Distribute with a Dubai branch and `envId = auh` → 400 "The branch is in another environment."
3. Distribute a phone checklist with environment and product, no branch → 201; the assignment returns the three fields.
4. The CX manager saves `ms_branches` with a row removed → 400; with the row switched off → saved, version + 1, audit line.
5. A CX team member saves `ms_branches` → 403.
6. A visit with a critical fail in Abu Dhabi opens one case with `envId = auh`, the owner from `ownerByEnv.auh`, the branch in `visit.where`; a replayed submit opens no second case.
7. `actionsProposedBy = agent`: the case opens with drafted actions marked `proposedBy: agent`; the CX team edits one, the edit is in the audit log.
8. `actionsProposedBy = cx_team`: the case opens with no action; the CX manager's review is refused until one is added.
9. The Dubai environment manager lists `/ms/assignments` and sees only Dubai visits.
10. The shopper's task shows the branch and environment, never the score.
11. Live test `ms-visit-place.integration.test.ts` covering 1–8.

## 8. After this

- Move distribution and the shopper's tasks from the `ms-assignments` / `ms-shoppers` collections to `/ms/assignments` and `/ms/my-tasks` (the frontend calls stay the same, as with the checklists in cx-pkg14).
- Remove "mystery shopper visit-assignment fields" from the "Integrations, waiting on others" list in the build notes.
