# HR performance from Odoo + adjustable HR SLAs: backend spec

29 Nov 2026 · Frontend: `pages/settings/HrTeamPerf.tsx`, `components/hr/HrPeopleTabs.tsx`, `data/hrPeople.ts`, `data/hrSla.ts`, `utils/hrSla.ts` (+ tests)
Odoo side: Claude Doc "CX Portal: Odoo HR integration, technical request" (sections 2, 4, 4.1, 5, 6).

## 1. What the screen does

HR performance page (`/settings/hr-team`), open to HR roles and admins, not CX. Seven tabs:

| Tab | Source | New |
|---|---|---|
| Call-center requests (IVR) | Call center IVR + Odoo IVR record (doc 4.1) | Odoo link added |
| Recruitment (Odoo) | `hr.applicant`, `hr.job` | — |
| Operations | Odoo HR requests | — |
| **Employees (Odoo)** | `hr.employee`, `hr.department`, `hr.job`, category tag | Yes |
| **Performance (KPIs)** | KPI definitions + scores per employee and period | Yes |
| **SLAs and KPIs settings** | Rules stored in the portal, evaluated on Odoo events | Yes |
| Conduct cases | Mystery shopper | — |

**Environment filter on every tab** (Dubai `dub`, Abu Dhabi `auh`, PSI Assets `ast`, PSI-AI `ai`). An environment manager is fixed to their own environment (server-side, not only in the UI).

## 2. Data the backend stores (synced from Odoo, read-only)

All tables carry `env_id` and `odoo_id`. Sync every 15 min on `write_date`; first load 24 months.

- `hr_employee`: ref, env_id, department_id, job_id, manager_ref, customer_facing (from the category tag, fallback: department flag), joined_on, active, departed_on.
- `hr_department`: id, name_en/ar, parent → division, customer_facing.
- `hr_job`: id, name_en/ar, department_id.
- `hr_kpi`: id, job_id, name_en/ar, type (`quantitative` | `soft_skill`), weight % (sum 100 per job, validate on sync), objective, target, unit, higher_is_better, cycle (`monthly|quarterly|half_year|yearly`), source (`odoo|excel|not_recorded`).
- `hr_kpi_score`: employee_ref, kpi_id, **env_id at that period**, period (YYYY-MM or cycle id), actual, score (actual vs target, cap 120).
- `hr_event`: the events feed for SLAs (section 3): record_id, area, env_id, type (request type), event_id, at (UTC), source.

Employees are shown by reference and job, never by name, in this page.

## 3. Adjustable SLAs (the engine)

Odoo has no SLAs. HR sets them in the portal; no developer per rule.

### 3.1 Rule (table `hr_sla_rule`)

| Field | Notes |
|---|---|
| id, name_en, name_ar | |
| area | `ivr` · `recruitment` · `onboarding` · `exit` · `requests` (new areas = new event catalog entries, config not code) |
| start_event, end_event | From the event catalog of the area; must differ |
| target, unit | > 0; `working_days` or `hours` |
| warn_pct | 1–100: amber when an open record passes this share of the target |
| envs[] | Empty = all environments |
| request_types[] | Only for `requests`; empty = all |
| active | Switch off keeps history |
| updated_by, updated_at | Every add / edit / switch is written to the audit log |

Who edits: HR manager and admin. HR specialists see, do not edit.

### 3.2 Event catalog (seed, extendable)

| Area | Events (id → Odoo source) |
|---|---|
| ivr | received → IVR call time; first_attempt; reached → first successful callback; closed → IVR record closed |
| recruitment | vacancy_approved; applied → `hr.applicant.create_date`; screening / interview / offer → `stage_id` change; hired → hired stage |
| onboarding | joined → first contract date; accounts_ready; documents_complete; onboarding_done → last activity of the plan |
| exit | resigned; last_day → `departure_date`; access_removed (CRM, My Leads, Avaya); exit_done |
| requests | submitted; approved; closed |
| any | cancelled → refused / withdrawn / cancelled (record is then **not measured**) |

Stage changes come from `mail.tracking.value` (or an Odoo webhook). Map Odoo stage names → event ids in config, so renaming a stage in Odoo does not break rules.

### 3.3 Evaluation (same as `utils/hrSla.ts`)

For each active rule × each record of its area, env and request type:

1. No start event → skip. Cancelled with no end event → skip.
2. elapsed = time from start to (end or now), counting **Monday–Friday only**, Gulf time (UTC+4). Unit `hours` → hours, `working_days` → working ms ÷ 24 h. Public holidays: later from `resource.calendar.leaves`.
3. Status: closed → `met` (≤ target) or `breached`; open → `overdue` (> target), `at_risk` (≥ warn_pct × target), else `on_track`.
4. Summary per rule, env and period: met, breached, at_risk, overdue, compliance = met ÷ (met + breached), median of closed. A closed record counts in the period it closed; open records always count.

Run on every sync and nightly; store results in `hr_sla_result` (rule_id, record_id, status, value, evaluated_at) so the page reads, not computes. **A rule change re-evaluates all records** for that rule (history follows the current rule; keep `rule_version` on results if HR wants old targets kept).

### 3.4 Notifications (later)

Open record entering `at_risk` or `overdue` → notify the assigned HR specialist; daily digest to HR manager. Not in the prototype.

## 4. API

| Method | Path | Notes |
|---|---|---|
| GET | `/api/hr/employees?env&department&customerFacing&status&page` | |
| GET | `/api/hr/kpis?job&type&env&period` | definitions + averaged actual/score, count below 80% |
| GET | `/api/hr/sla/rules` | |
| POST / PUT | `/api/hr/sla/rules[/{id}]` | validates as `validateRule`; audit |
| PATCH | `/api/hr/sla/rules/{id}/active` | audit |
| GET | `/api/hr/sla/summary?env&area&since` | one row per rule |
| GET | `/api/hr/sla/rules/{id}/attention?env&since` | breached / overdue / at risk, worst first |
| GET | `/api/hr/sla/events` | the event catalog for the rule editor |

All endpoints enforce role (HR roles, admin) and env scope server-side.

## 5. Acceptance

- Every number on the four Odoo tabs changes with the environment filter; env managers cannot see other environments through the API.
- HR manager adds a rule (e.g. "Onboarding 10 working days") and sees compliance at once, no deploy.
- Switching a rule off removes it from totals; the audit log shows who did it.
- Weekend days do not count; cancelled/refused records are not measured.
- A KPI with source `not_recorded` shows as a gap, not as zero.
