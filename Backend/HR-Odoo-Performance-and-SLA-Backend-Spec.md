# HR performance from Odoo + adjustable HR SLAs: backend spec

29 Nov 2026 · Frontend: `pages/settings/HrTeamPerf.tsx`, `components/hr/HrPeopleTabs.tsx`, `components/hr/HrProfileTabs.tsx`, `data/hrPeople.ts`, `data/hrSla.ts`, `data/hrProfile.ts`, `utils/hrSla.ts`, `utils/employeePersona.ts` (+ tests), `auth/access.ts`
Odoo side: Claude Doc "CX Portal: Odoo HR integration, technical request" (sections 2, 4, 4.1, 5, 6).

## 1. What the screen does

HR performance page (`/settings/hr-team`). **Access (29 Nov, owner): HR director (`hrmgr`), Super admin (`admin`) and Admin (`useradmin`) only.** Not the CX manager, CX team, HR specialist, environment managers, executives or any custom role. Enforce on every API, not only the menu. Eleven tabs:

| Tab | Source | New |
|---|---|---|
| Call-center requests (IVR) | Call center IVR + Odoo IVR record (doc 4.1) | Odoo link added |
| Recruitment (Odoo) | `hr.applicant`, `hr.job` | — |
| Operations | Odoo HR requests | — |
| **Employees (Odoo)** | `hr.employee`, `hr.department`, `hr.job`, category tag | Yes |
| **Performance (KPIs)** | KPI definitions + scores per employee and period | Yes |
| **Onboarding and exit** | Activity plans (`mail.activity`) per case | Yes |
| **Appraisals** | `hr.appraisal` | Yes |
| **Employee personas** | Computed from KPI scores + skill levels | Yes |
| **SLAs and KPIs settings** | Rules stored in the portal, evaluated on Odoo events | Yes |
| **Odoo connection** | Sync status per model + Excel KPI uploads | Yes |
| Conduct cases | Mystery shopper | — |

Plus the **employee profile panel**, opened by clicking an employee reference on Employees, Appraisals or Personas.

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

Who edits: HR director, Super admin and Admin (the only roles that open the page).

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

All endpoints enforce role (`hrmgr`, `admin`, `useradmin`) and env scope server-side.

## 5. Acceptance

- Every number on the four Odoo tabs changes with the environment filter; env managers cannot see other environments through the API.
- HR manager adds a rule (e.g. "Onboarding 10 working days") and sees compliance at once, no deploy.
- Switching a rule off removes it from totals; the audit log shows who did it.
- Weekend days do not count; cancelled/refused records are not measured.
- A KPI with source `not_recorded` shows as a gap, not as zero.

## 6. Employee profile panel

`GET /api/hr/employees/{ref}/profile?env` returns:

- Header: ref, job, department, division, environment, customer-facing, joined on. Shown by reference, never by name.
- Persona with its signals (results %, skills vs target %, trend) and the suggested action (section 8).
- Scorecard: every KPI of the job × the last 3 periods (actual, unit; below 80% flagged). A KPI with source `not_recorded` shows "not recorded".
- Skills: level (1–5) per skill against the job's target level (`hr.employee.skill` + a target table per job, see 8.2).
- Appraisals: each cycle with status and rating (1–5 with the Odoo label).
- Environment history: moves (from, to, date). Each KPI score keeps the employee's env **at that period**.

## 7. Appraisals tab

Source `hr.appraisal` (+ cycle dates from Odoo or set by HR).

| Field | Notes |
|---|---|
| employee_ref, cycle_id, env_id (at the cycle), manager_ref | |
| status | `not_started` · `self_review` · `manager_review` · `done` (map Odoo states in config) |
| rating | 1..5 once done |

Screen: cycle picker, deadline and days left, counts per status (not started becomes **late** once the deadline passed), rating distribution, progress by department, list of open appraisals → profile.

`GET /api/hr/appraisals?cycle&env` · `GET /api/hr/appraisal-cycles`

## 8. Employee personas

A **performance pattern from work data only** (KPI results, skills vs job target, trend). Not a personality profile; no free text, no AI guess. Same logic as `utils/employeePersona.ts`.

### 8.1 Signals per active employee

- results = average of the employee's **quantitative** KPI scores (capped at 100) over the last 3 periods.
- skills = average of (level ÷ job target level × 100) over the skills the job needs.
- trend = average results in the last period − first period (points); null with fewer than 2 periods.

### 8.2 Rules (first match wins)

| Order | Persona | Rule | Suggested action |
|---|---|---|---|
| 1 | Not enough data | no results | Record the job's KPIs |
| 2 | Star performer | results ≥ 90 and skills ≥ 100 (or no skills) | Recognise; buddy or trainer |
| 3 | Needs support | results < 70 and skills < 100 | Development plan with L&D |
| 4 | Rising | trend ≥ +8 | Acknowledge, keep coaching |
| 5 | Slipping | trend ≤ −8 | Manager check-in this month |
| 6 | Results-driven | results ≥ 90 | Soft-skills coaching |
| 7 | Relationship builder | skills ≥ 100 and results < 80 | Conversion coaching; pair with a star |
| 8 | Steady | otherwise | Normal appraisal |

Thresholds (90, 70, 80, ±8) should be config, editable later by the HR director. Store the target level per skill per job (`hr_skill_target`: job_id, skill_id, level), from Odoo if HR keeps it there, else set in the portal.

Recompute nightly and after each KPI sync or Excel upload; store `hr_employee_persona` (employee_ref, persona_id, results, skills, trend, computed_at) so history can be shown later.

`GET /api/hr/personas?env&customerFacing&department` → counts per persona + employees of a persona.

## 9. Onboarding and exit tab

Source: Odoo activity plans per case (onboarding, offboarding).

- `hr_lifecycle_case`: id, kind (`onboarding|exit`), employee_ref, env_id, job_id, key_date (joining day or last working day).
- `hr_lifecycle_step`: case_id, step_id, owner (`hr|it|manager|finance`), customer_impact (bool), done_on.
- Step catalog (config, mapped to Odoo activity types):
  - Onboarding: contract signed · **CRM / My Leads / Avaya accounts** (IT, customers) · mandatory documents · **induction and product training** (manager, customers) · probation goals.
  - Exit: resignation accepted · **customers and leads handed over** (manager, customers) · **CRM / My Leads / Avaya access removed** (IT, customers) · clearance · exit interview.
- KPI on the screen: cases past their key date with a customer-impact step not done ("started without accounts or training" / "left with access or customers not handed over").
- SLAs for these steps are rules in section 3 (areas `onboarding`, `exit`).

`GET /api/hr/lifecycle?kind&env`

## 10. Odoo connection tab

- Per model: label, Odoo model, record count, last sync, state (`ok` · `late` = no sync for over 1 hour · `not_connected`). From the sync job log.
- **Excel upload for KPIs Odoo does not hold**: columns employee_ref, kpi_id, period, actual. Validate each row (employee exists and active in that period, KPI belongs to the employee's job, number); store valid rows in `hr_kpi_score` with source `excel`; return rejected rows with the reason. Keep `hr_kpi_upload` (file, period, kpi_ids, rows, rejected, uploaded_by, uploaded_on) and the file itself for audit.
- KPIs with source `not_recorded`: listed so HR decides (Odoo or Excel).

`GET /api/hr/sync-status` · `POST /api/hr/kpi-uploads` (multipart) · `GET /api/hr/kpi-uploads`

## 11. Extra acceptance (29 Nov)

- An HR specialist, CX manager or custom role opening `/settings/hr-team` or any `/api/hr/*` gets 403; HR director, Super admin and Admin get the page.
- Clicking an employee anywhere opens the same profile; all numbers respect the environment filter.
- Personas recompute after an Excel upload; the rule text and action shown match section 8.2.
- An exit case past the last day with access not removed is counted and shown red.
