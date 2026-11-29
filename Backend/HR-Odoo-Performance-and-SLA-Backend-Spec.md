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
| **Odoo connection (data sources)** | Sync status per source (Odoo, CRM), source of each KPI, employees linked to the CRM | Yes |
| Conduct cases | Mystery shopper | — |

Plus the **employee profile panel**, opened by clicking an employee reference on Employees, Appraisals or Personas.

**Environment filter on every tab** (Dubai `dub`, Abu Dhabi `auh`, PSI Assets `ast`, PSI-AI `ai`). An environment manager is fixed to their own environment (server-side, not only in the UI).

## 2. Data the backend stores (synced from Odoo, read-only)

All tables carry `env_id` and `odoo_id`. Sync every 15 min on `write_date`; first load 24 months.

- `hr_employee`: ref, env_id, department_id, job_id, manager_ref, customer_facing (from the category tag, fallback: department flag), joined_on, active, departed_on.
- `hr_department`: id, name_en/ar, parent → division, customer_facing.
- `hr_job`: id, name_en/ar, department_id.
- `hr_kpi`: id, job_id, name_en/ar, type (`quantitative` | `soft_skill`), weight % (sum 100 per job, validate on sync), objective, target, unit, higher_is_better, cycle (`monthly|quarterly|half_year|yearly`), source (`odoo|crm|not_recorded`).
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
| GET | `/api/v1/hr/employees?env&department&customerFacing&status&page` | |
| GET | `/api/v1/hr/kpis?job&type&env&period` | definitions + averaged actual/score, count below 80% |
| GET | `/api/v1/hr/sla/rules` | |
| POST / PUT | `/api/v1/hr/sla/rules[/{id}]` | validates as `validateRule`; audit |
| PATCH | `/api/v1/hr/sla/rules/{id}/active` | audit |
| GET | `/api/v1/hr/sla/summary?env&area&since` | one row per rule |
| GET | `/api/v1/hr/sla/rules/{id}/attention?env&since` | breached / overdue / at risk, worst first |
| GET | `/api/v1/hr/sla/events` | the event catalog for the rule editor |

All endpoints enforce role (`hrmgr`, `admin`, `useradmin`) and env scope server-side.

## 5. Acceptance

- Every number on the four Odoo tabs changes with the environment filter; env managers cannot see other environments through the API.
- HR manager adds a rule (e.g. "Onboarding 10 working days") and sees compliance at once, no deploy.
- Switching a rule off removes it from totals; the audit log shows who did it.
- Weekend days do not count; cancelled/refused records are not measured.
- A KPI with source `not_recorded` shows as a gap, not as zero.

## 6. Employee profile panel

`GET /api/v1/hr/employees/{ref}/profile?env` returns:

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

`GET /api/v1/hr/appraisals?cycle&env` · `GET /api/v1/hr/appraisal-cycles`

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

Recompute nightly and after each Odoo or CRM sync; store `hr_employee_persona` (employee_ref, persona_id, results, skills, trend, computed_at) so history can be shown later.

`GET /api/v1/hr/personas?env&customerFacing&department` → counts per persona + employees of a persona.

## 9. Onboarding and exit tab

Source: Odoo activity plans per case (onboarding, offboarding).

- `hr_lifecycle_case`: id, kind (`onboarding|exit`), employee_ref, env_id, job_id, key_date (joining day or last working day).
- `hr_lifecycle_step`: case_id, step_id, owner (`hr|it|manager|finance`), customer_impact (bool), done_on.
- Step catalog (config, mapped to Odoo activity types):
  - Onboarding: contract signed · **CRM / My Leads / Avaya accounts** (IT, customers) · mandatory documents · **induction and product training** (manager, customers) · probation goals.
  - Exit: resignation accepted · **customers and leads handed over** (manager, customers) · **CRM / My Leads / Avaya access removed** (IT, customers) · clearance · exit interview.
- KPI on the screen: cases past their key date with a customer-impact step not done ("started without accounts or training" / "left with access or customers not handed over").
- SLAs for these steps are rules in section 3 (areas `onboarding`, `exit`).

`GET /api/v1/hr/lifecycle?kind&env`

## 10. Data sources tab (was "Odoo connection")

- Per source: label, system and model, record count, last sync, state (`ok` · `late` = no sync for over 1 hour · `not_connected`). From the sync job log. Sources: the Odoo models, plus **CRM results** (leads, activities, deals, leases, maintenance).
- **Source of each KPI**, one table: KPI, job, read from (`odoo` | `crm` | `not_recorded`).
- **Employees linked to the CRM**: count of active employees in CRM-measured jobs that have a `crm_user_id`, and the ones still missing it.
- **KPIs no system records yet** (`not_recorded`): listed as gaps for HR to decide where they are recorded.
- **No file upload.** There is no Excel or manual entry path for KPI results (owner, 29 Nov). Remove `POST/GET /api/v1/hr/kpi-uploads`, the `hr_kpi_upload` table and the `HrKpiUploaded` audit kind if already built.

`GET /api/v1/hr/sync-status` · `GET /api/v1/hr/kpi-sources` · `GET /api/v1/hr/crm-links`

## 11. Extra acceptance (29 Nov)

- An HR specialist, CX manager or custom role opening `/settings/hr-team` or any `/api/v1/hr/*` gets 403; HR director, Super admin and Admin get the page.
- Clicking an employee anywhere opens the same profile; all numbers respect the environment filter.
- Personas recompute after each Odoo or CRM sync; the rule text and action shown match section 8.2.
- An exit case past the last day with access not removed is counted and shown red.

## 12. Changes of 29 Nov (second round) and alignment with the backend build

The frontend now matches the backend's Working Context of 29 Nov, with these changes the backend must pick up.

### 12.1 Names, contacts and search (changes "employees by reference only")

The owner asked for the employee's name, email and phone on this page. The page is open to the HR director, the Super admin and the Admin only, so the backend should **return names and contacts for these three roles** (still never in any other page or role).

New fields on `hr_employee` (from `hr.employee`): `name` (en/ar), `work_email`, `mobile_phone`, `grade`, `contract_type` (`full_time|part_time|probation`), `work_location`, `languages[]`, `manager_ref` (from `parent_id`); and two lists for the profile: `trainings[]` (name, date; from L&D or Odoo eLearning) and `recognitions[]` (name, date; recorded by HR).

`GET /api/v1/hr/employees?q&env&division&department&customerFacing&persona&status&page`:
- `q` matches employee number, name (en/ar), email, department, division or job (contains, case-insensitive); a phone number matches on 3 or more digits, ignoring spaces and `+`.
- Each row carries the persona id and the three signals, so the list can be filtered and shown by persona.

### 12.2 Export

`GET /api/v1/hr/employees/export?…same filters…` returns CSV: reference, name, email, phone, environment, division, department, job, grade, contract, manager, customer-facing, joined, status, persona, results %, skills vs target %, trend.
Gate: the **per-person export permission** (as everywhere else), plus the three HR roles; write `DataExported` to the audit log. The sample HR director has the permission switched on.

### 12.3 Employee profile (all details)

`GET /api/v1/hr/employees/{ref}/profile` adds: name, email, mobile, office, direct manager (name + ref, clickable), team size (active direct reports), grade, contract, joined + years of service, languages, training completed, recognition. The rest as section 6.

### 12.4 Persona criteria adjustable (`hr_persona_thresholds`)

Values: `high` 90, `gap` 80, `low` 70, `trend` 8, `skills` 100. Validation: low < gap ≤ high ≤ 100; 1 ≤ trend ≤ 50; 50 ≤ skills ≤ 150. Editable by the HR director, Super admin and Admin from "Adjust the criteria" on the Personas tab; recompute every persona on save.
Rules as built (matches the backend's `[Proposed]` items): no skill levels counts as **below** target for "needs support"; a star needs skills at target **or** none recorded.
Each persona opens a panel with: who these employees are, the rule with the current thresholds, its position in the rule order, why the line sits there, how the three signals are calculated, what to do, and the employees in it. Texts: `PERSONA_DETAIL` and `SIGNALS_EXPLAINED` in `utils/employeePersona.ts` (serve them from the backend or keep them in the frontend).

### 12.5 Odoo stage mapping (`hr_stage_map`)

Shown and editable on the SLAs and KPIs settings tab: Odoo stage name + model (`hr.applicant`, `approval.request`) → portal event, or `cancelled` (not measured), or `ignore`. Default map in `data/hrSla.ts` (`DEFAULT_STAGE_MAP`). Changes are audited.

### 12.6 Calendar

The SLA engine takes the working weekdays and holidays from the rules setting (Settings, Rules), as the backend does; the frontend no longer hard-codes Monday to Friday.

### 12.7 Audit kinds (frontend extended)

`hr_sla_rule_added`, `hr_sla_rule_edited` (also used for a stage-map change), `hr_sla_rule_switched` (= backend HrSlaRuleAdded, HrSlaRuleEdited, HrSlaRuleSwitched; **HrKpiUploaded is dropped**, see 13) and a new one, **`hr_persona_thresholds_changed`**, which the backend should add as `HrPersonaThresholdsChanged`.

### 12.8 Excel upload

Removed (see section 13).

### 12.9 Route prefix

Every path in this spec now uses `/api/v1/hr` as built.

## 13. Changes of 29 Nov (third round): one source per number, no files, no call-center agents

### 13.1 KPI results come from the system that records the work

`hr_kpi.source` is now `odoo` | `crm` | `not_recorded` (`excel` removed).

| Job | KPIs | Read from |
|---|---|---|
| Sales agent | First response within SLA %, lead activities on time %, lead conversion %, customer score /5 | **CRM**, the same records and formulas as the Sales agents report (`agentMetrics` in `data/agents.ts`: `firstOnTimePct`, `actsOnTimePct`, `conversionPct`, `avgScore`), per calendar month |
| Leasing agent | Leases signed, renewal rate | CRM |
| After-Sales officer | Maintenance closed on time | CRM |
| Sales support officer | Requests answered the same day | CRM |
| Recruiter | Time to hire, hires against target | Odoo |
| Purchasing officer | Discount negotiated, delivery on time | Odoo (Purchase) |
| Accountant | Month-end close on time | not recorded yet (gap) |
| All | Soft skills, appraisals | Odoo |

Rule: the HR page never computes its own version of a CRM number. A sales agent's KPI actual for a month = the Sales agents report's figure for that agent and month. Build one CRM metrics service and call it from both.
`hr_kpi_score` keeps only Odoo-recorded results; CRM results are computed from the CRM records per employee and period (cache them if needed, with `source = crm`).

### 13.2 Identity mapping Odoo ↔ CRM

New field `hr_employee.crm_user_id` (from Odoo `x_crm_user_id`, or matched on identical work email). An employee in a CRM-measured job without it gets **no** CRM KPI results (empty, flagged on the Data sources tab); nothing is guessed. Requested from Mahmoud in the Odoo doc (section 5, "Employee ↔ CRM link").

### 13.3 No call-center agents

PSI has no inbound call-center agents: inbound goes to the IVR or the AI line, outbound is AI. The IVR / AI does not transfer to HR or Sales; it records a request and HR (or Sales) calls back. So:
- the "Call center" department and the "Call center agent" job are removed from the sample data, with their KPIs (calls handled, QA score, engagement);
- the IVR area of the SLAs is "IVR / AI requests" (request left → HR reached the caller → closed);
- the Odoo IVR record (doc section 4.1) is the HR follow-up of a request left through the IVR or the AI line.

### 13.4 Removed

`excel` KPI source · `hr_kpi_upload` · `POST/GET /api/v1/hr/kpi-uploads` · audit kind `HrKpiUploaded` (frontend `hr_kpi_uploaded` removed) · the call-center job and department in seeders.
