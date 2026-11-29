# PropX Property Management ↔ CX Portal: surveys, triggers, alerts and KPIs — backend spec

29 Nov 2026 · Owner: Manaf Obeidat (Delivery & CX Manager)
PropX technical owner: Yahya
Sources: PM BRD 4 (SLA and Alerts v3.1, 25 Nov 2026), PM BRD 5 (Email Templates v1.1, 29 Nov 2026), PM BRD 6 (Business Flows v1.0, 29 Nov 2026)
Request sent to PropX: Claude Doc "CX Portal and PropX Property Management: survey triggers, data and KPIs" (https://claude.ai/artifact/QAfq8FtnDEcpewBYPxsnmJ)
Related: `Call-Survey-Rule-Backend-Spec.md` (same survey engine), `Backend-Working-Context.md`, the existing Maintenance follow-up page (`pages/settings/MaintenancePerf.tsx`, `data/maintenance.ts`)

---

## 0. Decisions (owner, 29 Nov)

1. **The CX Portal does not interfere with how PropX works.** No new steps, emails, links, SLAs or alerts in PropX. BRD 4, 5 and 6 stay as they are.
2. **The CX Portal only reads:** the KPIs that come out of PropX, and the triggers we pull from it.
3. **Surveys are sent by the CX Portal, not by PropX.** PropX sends a trigger (event) and the data; the portal builds, sends, reminds and stores the survey.
4. **Purpose:** collect evidence (surveys, then interviews after the surveys, or a mystery-shopper scenario to investigate further) so corrective actions and process gaps are based on solid evidence, not assumptions.
5. PropX is read-only for us: the portal never writes into PropX.

---

## 1. Scope

| In scope | Out of scope |
|---|---|
| Receiving 16 PropX events (6 survey triggers, 10 CX alerts) + suppression status | Changing PropX flows, emails, links, SLA values |
| Sending 6 surveys (S1–S6) through the existing survey engine | Vendor, staff or developer surveys |
| Storing event payloads and linking answers to people and records | Payments, card or bank data |
| Read-only sync of PropX history (requests, jobs, sign-offs, approvals, inspections, deposits, AMC, notices, case status, emails sent) | Building reports inside PropX |
| Computing the KPIs listed in section 7 | Writing back into PropX |
| CX alerts into Problems and fixes / close the loop; interview or mystery-shopper follow-up | |

---

## 2. Surveys (S1–S6)

Sent by WhatsApp first, then SMS, then email; Arabic or English (contact's preferred language, else both); between 09:00 and 21:00 Gulf time (UTC+4). Scales: CSAT 1–5 (very dissatisfied → very satisfied), CES 1–5 (very difficult → very easy), NPS 0–10. A low score (CSAT or CES 1–2, NPS 0–6) shows the follow-up question and creates a CX follow-up item (call, interview or mystery-shopper visit).

| # | Survey | PropX stage (BRD 6) | Trigger event | Sent to | Delay after event | Instruments |
|---|---|---|---|---|---|---|
| S1 | Repair done | Repairs, Part E (sign-off) | `repair.signed_off` | The person who signed off: tenant, or owner of a vacant unit | 2 hours | CSAT + CES + vendor items |
| S2 | Planned maintenance visit | Preventive maintenance (AMC), step 7 | `amc_visit.completed` | Tenant, or owner of a vacant unit | 2 hours | CSAT |
| S3 | Move-in | Inspections, Part B | `inspection.signed` with type = move_in | Tenant | 3 days | CES + CSAT |
| S4 | Lease renewal | Tenancy under management, step 6 | `tenancy.renewed` | Tenant | 7 days | NPS + CES |
| S5 | Move-out and deposit | Deposits, step 6 | `deposit.refund_paid` | Tenant who moved out | 2 days | CSAT + NPS |
| S6a | Owner: agreement start | Taking on a property, step 8 | `agreement.activated` | Each owner on the agreement, separately | 7 days | CES + CSAT |
| S6b | Owner: agreement renewal | Taking on a property, Part C step 12 | `agreement.renewed` | Each owner, separately | 7 days | NPS + CSAT |

If the delay lands outside 09:00–21:00, send at 09:00 the next day.

### 2.1 Questions (store as survey templates, bilingual, editable later in Surveys hub)

**S1 · Repair done (tenant or owner)**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | CSAT 1–5 | How satisfied are you with how your repair was handled? | ما مدى رضاك عن طريقة معالجة طلب الصيانة؟ | required |
| 2 | CES 1–5 | How easy was it to get your repair done? | كم كان من السهل إنجاز الصيانة؟ | required |
| 3a | Rating 1–5 | The technician came on time | الحضور في الموعد | vendor item |
| 3b | Rating 1–5 | Quality of the work | جودة العمل | vendor item |
| 3c | Rating 1–5 | Left the place clean | ترك المكان نظيفاً | vendor item |
| 3d | Rating 1–5 | Behaviour and communication | السلوك والتواصل | vendor item |
| 4 | Single choice: Yes / Partly / No | Did we keep you informed until the work was done? | هل أبقيناك على اطلاع حتى انتهاء العمل؟ | required |
| 5 | Text | What should we have done better? | ما الذي كان علينا فعله بشكل أفضل؟ | shown when Q1 or Q2 is 1–2 |

Items 3a–3d use the same criteria as the vendor evaluation form already in the Maintenance page (`data/maintenance.ts`: on time, quality, clean, conduct) and feed the vendor score as the **customer** evaluation.

**S2 · Planned maintenance visit (AMC)**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | CSAT 1–5 | How satisfied are you with today's maintenance visit? | ما مدى رضاك عن زيارة الصيانة اليوم؟ | required |
| 2 | Yes / No | Did the team come on the date we told you? | هل حضر الفريق في الموعد الذي أبلغناك به؟ | required |
| 3 | Text | What went wrong? | ما الذي لم يكن جيداً؟ | shown when Q1 is 1–2 |

**S3 · Move-in (tenant)**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | CES 1–5 | How easy was it to move in? | كم كان من السهل الانتقال إلى الوحدة؟ | required |
| 2 | CSAT 1–5 | How satisfied are you with the condition of the unit when you received it? | ما مدى رضاك عن حالة الوحدة عند استلامها؟ | required |
| 3 | Yes / Partly / No | Was the inspection report clear and correct? | هل كان تقرير الفحص واضحاً وصحيحاً؟ | required |
| 4 | Text | What should we fix? | ما الذي يجب أن نصلحه؟ | shown when Q1 or Q2 is 1–2 |

**S4 · Lease renewal (tenant)**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | NPS 0–10 | How likely are you to recommend PSI to a friend or colleague? | ما مدى احتمال أن توصي بـ PSI لصديق أو زميل؟ | required |
| 2 | Text | What is the main reason for your score? | ما السبب الرئيسي لتقييمك؟ | optional (required when 0–6) |
| 3 | CES 1–5 | How easy was the renewal? | كم كان التجديد سهلاً؟ | required |

**S5 · Move-out and deposit (tenant)**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | CSAT 1–5 | How satisfied are you with the move-out and the return of your deposit? | ما مدى رضاك عن الإخلاء واسترداد التأمين؟ | required |
| 2 | Yes / Partly / No / No deductions | Were the deductions from your deposit explained clearly? | هل تم شرح الخصومات من التأمين بوضوح؟ | required |
| 3 | NPS 0–10 | How likely are you to recommend PSI to a friend or colleague? | ما مدى احتمال أن توصي بـ PSI لصديق أو زميل؟ | required |
| 4 | Text | What is the main reason for your score? | ما السبب الرئيسي لتقييمك؟ | optional (required when 0–6) |

**S6a · Owner: agreement start**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | CES 1–5 | How easy was it to sign the management agreement? | كم كان من السهل توقيع اتفاقية الإدارة؟ | required |
| 2 | CSAT 1–5 | How satisfied are you with how we explained the services and fees? | ما مدى رضاك عن شرحنا للخدمات والرسوم؟ | required |

**S6b · Owner: agreement renewal**

| # | Type | English | Arabic | Rule |
|---|---|---|---|---|
| 1 | NPS 0–10 | How likely are you to recommend PSI Property Management to another owner? | ما مدى احتمال أن توصي بإدارة العقارات في PSI لمالك آخر؟ | required |
| 2 | Text | What is the main reason for your score? | ما السبب الرئيسي لتقييمك؟ | optional (required when 0–6) |
| 3 | CSAT 1–5 | How satisfied are you with how we keep you informed about your property (approvals, repairs, rent)? | ما مدى رضاك عن إبقائك على اطلاع بخصوص عقارك (الموافقات، الصيانة، الإيجار)؟ | required |

### 2.2 Scoring (same as the rest of the portal)

- CSAT % = answers 4–5 ÷ all answers. CES % = answers 4–5 ÷ all answers. NPS = % promoters (9–10) − % detractors (0–6).
- Vendor customer score = average of 3a–3d (1–5), per vendor, per period; combined with the PSI staff evaluation already in the Maintenance page.
- A detractor (NPS 0–6) or a CSAT/CES 1–2 is added to the Detractor analysis and classified with the existing detractor reasons (`DETRACTOR_REASONS`), plus the text answers go to VoC.

---

## 3. Events PropX sends (16)

Each event is sent once, at the moment it happens. A resend carries the same `event_id`; the portal ignores duplicates.

### 3.1 Survey triggers

| # | Event type | Fires when (PropX) | BRD refs | Starts |
|---|---|---|---|---|
| 1 | `repair.signed_off` | Tenant or owner presses "Sign and approve" on P-06 / P-07, or staff record the approval by hand (D-13) | BRD 6 §5 step 17; E-017 / E-048 | S1 |
| 2 | `amc_visit.completed` | AMC visit and its job are Completed after sign-off | BRD 6 §6 step 7; E-115 | S2 |
| 3 | `inspection.signed` (inspection.type = move_in) | Tenant signs the move-in report on P-12, or staff record it | BRD 6 §7 step 7; E-094 | S3 |
| 4 | `tenancy.renewed` | The renewed tenancy becomes Active | BRD 6 §2 step 6 | S4 |
| 5 | `deposit.refund_paid` | Staff record the refund as paid | BRD 6 §4 step 6; E-100 | S5 |
| 6 | `agreement.activated` / `agreement.renewed` | Agreement Active (Submit), or a renewal draft activated (old one shows Renewed) | BRD 6 §1 steps 8 and 12 | S6a / S6b |

### 3.2 CX alert events (no survey)

| # | Event type | Fires when (PropX) | BRD refs | What the portal does |
|---|---|---|---|---|
| 7 | `repair.signoff_rejected` | "Not done" on the sign-off page | E-044 | CX alert; signal type "maintenance: work not accepted" |
| 8 | `repair.closed_after_rejection` | Staff close a request after a rejected sign-off | E-024 / E-034 | CX alert; candidate for a CX call (unresolved problem) |
| 9 | `repair.vendor_not_done` | Vendor answers "not done yet" (send every time; payload carries the count) | E-040, E-039 (2nd+) | Alert from the 2nd time; vendor reliability KPI |
| 10 | `repair.escalated` | ESCALATION email sent (24 h after late) | AL-03, E-075–E-077 | CX alert; SLA breach evidence |
| 11 | `owner_link.expired` | An owner decision link expires unanswered | AL-13, E-061/E-062 | CX alert (repair stuck waiting for owner); owner journey KPI |
| 12 | `inspection.tenant_disagreed` | Tenant does not agree with the report | E-095 | CX alert; dispute at move-in / move-out |
| 13 | `deposit.refund_overdue` | Refund still unpaid 30 days after approval | TL-10, FL-08 (screen only in PropX today) | CX alert; close-the-loop item |
| 14 | `amc_visit.missed` | Visit marked Missed (8th day or by a user) | AL-19, E-120 | CX alert; tenant was not told in PropX |
| 15 | `request.cancelled` | A maintenance request is cancelled | BRD 6 §5 step 21 | CX check that the tenant was told; no survey |
| 16 | `status.suppress` / `status.unsuppress` | Collection case opened / closed; legal case opened / closed; Eviction or Violation notice issued / withdrawn | BRD 6 §3, §9, §10 | Survey suppression (section 5) |

Alerts 7–15 create a row in the CX inbox / Problems and fixes as signals (source `propx`), routed by the escalation matrix. The CX team decides: call, interview, mystery-shopper scenario, or corrective action. One occurrence is enough to show the alert; patterns follow the normal signal rules (30-day window; 5 of the same type, or 3 on the same vendor or property manager).

---

## 4. Event payload

### 4.1 Envelope (every event)

| Field | Type | Notes |
|---|---|---|
| `event_id` | string | Unique; idempotency key |
| `event_type` | string | From section 3 |
| `occurred_at` | ISO 8601 UTC | When it happened in PropX |
| `environment` | `dub` \| `auh` \| `ast` \| `ai` | Required; drives env scope |
| `unit` | object | `id`, `number`, `property_id`, `property_name`, `community` |
| `agreement` | object | `number` (PMA-…), `status`, `start`, `end` |
| `tenancy` | object \| null | `id`, `status`, `start`, `end` |

### 4.2 People

| Key | Fields |
|---|---|
| `owners[]` | `contact_id` (same id as the CRM), `name`, `mobile`, `email`, `language`, `kind` (individual / company); all owners |
| `tenant` | `contact_id`, `name`, `mobile`, `email`, `language`; `reported_by` when the reporter is someone else |
| `answered_by` | `role` (tenant / owner / staff_by_hand), `contact_id`, `name_as_signed`, `signed_at` (sign-offs, inspections, renewals) |
| `vendor` | `id`, `company_name`, `technician_name` (if held); for AMC, the maintenance company |
| `staff.property_manager` | `user_id`, `name` |
| `staff.follow_up[]` | `user_id`, `name`, `action` (logged / first_response / chased / sent_signoff) |
| `staff.checker` | `user_id`, `name` (checker of the work, or the inspector) |
| `staff.listing_agent` | `user_id`, `name` (tenancy events) |

### 4.3 The record behind the event (include the one that applies)

| Record | Fields |
|---|---|
| `request` | `ref`, `category`, `priority`, `issue`, `reported_by`, `logged_at`, `first_response_at`, `completed_at`, `cancelled_at`, `stage`, `vendors_asked`, `owner_decision` (approved / rejected, at), `rework_count`, `not_done_yet_count`, `respond_by`, `complete_by`, `sla.respond` (met / breached), `sla.complete` (met / breached), `escalated` (bool) |
| `signoff` | `result` (approved / not_done), `note`, `still_wrong_text`, `photo_count`, `answered_at`, `round` |
| `inspection` | `type` (move_in / periodic / move_out), `scheduled_date`, `walked_date`, `overall_rating`, `issues_count`, `tenant_agreed` (bool), `tenant_comment` |
| `deposit` | `held_amount`, `charges[]` (`amount`, `reason`), `disputed` (bool), `settlement_date`, `refund_amount`, `refund_paid_date` |
| `amc_visit` | `contract_id`, `planned_date`, `visit_date`, `status` (done / missed), `tasks_done` |
| `renewal` | `old_end`, `new_end`, `old_rent`, `new_rent` |
| `suppression` | `reason` (collection / legal / eviction / violation), `case_ref`, `opened_at` / `closed_at` |

No payment card or bank data. Mobile and email used only to send the survey; shown only to roles allowed to see names and mobiles.

### 4.4 Sample

```json
{
  "event_id": "evt-2026-000123",
  "event_type": "repair.signed_off",
  "occurred_at": "2026-11-29T08:40:00Z",
  "environment": "auh",
  "unit": { "id": "U-1204", "number": "1204", "property_id": "P-77", "property_name": "Golf Vista Residence" },
  "agreement": { "number": "PMA-2026-00042", "status": "active", "start": "2026-01-01", "end": "2026-12-31" },
  "tenancy": { "id": "T-5512", "status": "active", "start": "2026-03-01", "end": "2027-02-28" },
  "request": { "ref": "MR-2026-00841", "category": "AC", "priority": "urgent", "logged_at": "…", "completed_at": "…",
               "rework_count": 0, "not_done_yet_count": 1, "sla": { "respond": "met", "complete": "breached" }, "escalated": false },
  "signoff": { "result": "approved", "note": "", "round": 1, "answered_at": "…" },
  "answered_by": { "role": "tenant", "contact_id": "C-55120", "name_as_signed": "…", "signed_at": "…" },
  "tenant": { "contact_id": "C-55120", "name": "…", "mobile": "…", "email": "…", "language": "ar" },
  "owners": [{ "contact_id": "C-30011", "name": "…", "kind": "individual" }],
  "vendor": { "id": "V-208", "company_name": "…", "technician_name": "…" },
  "staff": { "property_manager": { "user_id": "U-17", "name": "…" },
             "follow_up": [{ "user_id": "U-22", "name": "…", "action": "sent_signoff" }],
             "checker": { "user_id": "U-31", "name": "…" } }
}
```

---

## 5. Contact rules and suppression (portal-side)

1. **Caps:** CSAT and CES at most once in 30 days per person; NPS at most once in 90 days. When two surveys fall due together, send one (priority: S5 > S4 > S6b > S1 > S3 > S6a > S2).
2. **Hours:** 09:00–21:00 Gulf time; else next 09:00.
3. **Language:** contact's preferred language; empty → Arabic and English together.
4. **Channel:** WhatsApp (approved Meta template), then SMS, then email. **DNCR check** on every number before sending; blocked → email only, or skip.
5. **Suppressed (no survey):** tenant with an open collection case, an open legal case, or an issued Eviction or Violation notice — until `status.unsuppress`. Store a `suppression` row per contact with reason and dates; the survey engine checks it at send time (not only at trigger time).
6. **No survey** on a request that is cancelled, or closed by staff after a rejected sign-off (those are alerts 8 and 15).
7. **Never surveyed:** vendors, staff, developers. Vendors are scored via S1 items 3a–3d and the PSI staff evaluation.
8. **Owners:** each owner surveyed separately, never one shared message (PropX sometimes emails all owners together; we don't).
9. Same person as both tenant and owner: one person, one cap (match by CRM `contact_id`).
10. All sends, skips and the skip reason are logged (`survey_send_log`): skipped_cap, skipped_hours (queued), skipped_suppressed, skipped_dncr, skipped_no_contact.

---

## 6. Data model (new tables)

| Table | Key fields |
|---|---|
| `propx_event` | `event_id` (PK, idempotent), `event_type`, `occurred_at`, `received_at`, `env_id`, `payload` (JSON), `processed_at`, `error` |
| `propx_request` | `ref` (PK), env, unit, property, category, priority, issue, reported_by, logged_at, first_response_at, completed_at, cancelled_at, stage, respond_by, complete_by, sla_respond, sla_complete, escalated, rework_count, not_done_yet_count, vendor_id, property_manager_id, owner_decision, owner_decision_at |
| `propx_request_stage` | request_ref, stage, from_at, to_at, by_user_id, **waiting_on** (staff / vendor / owner / tenant) — derived from stage (see 7.2) |
| `propx_vendor_job` | job id, request_ref, vendor_id, sent_at, accepted_at, declined_at, decline_reason, visit_date, due_at |
| `propx_vendor_answer` | job id, asked_at, answer (done / not_done_yet), reason, new_date, answered_at |
| `propx_signoff` | request_ref, round, sent_at, answered_at, result, note, still_wrong_text, photo_count, expired |
| `propx_owner_link` | id, type (repair_price / approval / service_charge / amc_renewal / agreement), request_ref?, owner_contact_id, sent_at, reminded_at, answered_at, result, expired |
| `propx_inspection` | id, type, unit, tenancy, scheduled, walked, rating, issues_count, tenant_agreed, tenant_comment, inspector_user_id |
| `propx_deposit` | tenancy, held, charges JSON, disputed, settlement_date, refund_amount, refund_approved_at, refund_paid_at |
| `propx_amc_visit` | contract_id, unit, planned_date, visit_date, status, vendor_id |
| `propx_notice` | id, type, target, issued_at, acknowledged_at, withdrawn_at |
| `propx_case_status` | contact_id, reason, case_ref, opened_at, closed_at (no amounts) |
| `propx_email_sent` | e_number, recipient_role, recipient_contact_id, request_ref, sent_at |
| `propx_person` | contact_id (= CRM id), name, mobile, email, language, roles (owner / tenant) |
| `propx_vendor` | id, company_name |
| `propx_staff` | user_id, name, role |
| `survey_suppression` | contact_id, reason, source (`propx`), from, to |
| `survey_instance` (existing engine) | + `trigger_event_id`, `survey_code` (S1…S6b), `context` (request_ref / tenancy / agreement, vendor_id, property_manager_id, checker_id) |

Every table carries `env_id`; env scope enforced on every API.

---

## 7. KPIs computed by the portal

### 7.1 List

| KPI | Definition | From |
|---|---|---|
| Respond on time % | Requests whose first response ≤ respond_by, by priority (Emergency 2 h, Urgent 24 h, Normal 48 h) | requests (BRD 4 §2) |
| Complete on time % | completed_at ≤ complete_by (24 / 72 / 168 h) | requests |
| Escalated requests | Count with `escalated` | requests / event 10 |
| Waiting time by party | Hours each request spent waiting on PSI staff, vendor, owner, tenant (7.2) | stage history |
| First-time fix rate | Signed off approved at round 1 ÷ requests signed off | sign-offs |
| Rework rate | Requests with rework_count ≥ 1 ÷ completed | sign-offs |
| Vendor reliability | Declines, not-done-yet answers per job, late visits, missed AMC visits | vendor jobs, AMC |
| Owner decision time | Median hours from owner link sent to answer; expired owner links | owner links |
| Customer kept informed | Share of requests where the tenant got every update email that applies (visit booked E-020, new date E-021, cancelled/new vendor E-022, rework E-023, closed E-024) | emails sent |
| Deposit refund time | Days approved → paid; refunds overdue > 30 days; dispute rate | deposits |
| Inspection disagreement rate | Inspections signed with tenant_agreed = false ÷ signed | inspections |
| AMC attendance | Completed ÷ (completed + missed) | AMC |
| CSAT / CES / NPS | Per survey, stage, vendor, property manager, property, environment, period | surveys joined to records |
| Vendor customer score | Average of S1 items 3a–3d per vendor | S1 |

### 7.2 Waiting-on mapping (PropX clocks never pause, G-01/G-02; we split the time so the right party is measured)

| Stage (BRD 6 states) | Waiting on |
|---|---|
| Logged (before first response) | PSI staff |
| Quotation requested | Vendor |
| Awaiting owner approval | Owner |
| Owner rejected (until next action) | PSI staff |
| Owner approved / Work order raised (before accept) | Vendor |
| In progress (accepted → done) | Vendor |
| Completed, sign-off Awaiting | Tenant (or owner, vacant unit) |
| Sign-off Not done → rework | Vendor |
| Sign-off Not done → staff decision | PSI staff |

The SLA result itself stays exactly as PropX computes it (calendar time, no pause). The waiting split is an extra view only.

---

## 8. Integration and sync

| Item | Design |
|---|---|
| Events | `POST /api/v1/integrations/propx/events` — HTTPS, JSON, HMAC-SHA256 signature header with a shared secret; respond 200 fast, process async; idempotent on `event_id`; reject unknown signature (401); store raw payload first |
| Fallback | If PropX cannot push: poll a PropX events table / API every 5 minutes with a cursor |
| Retries | PropX retries for 24 h with the same `event_id`; the portal tolerates out-of-order events (use `occurred_at`) |
| History sync | Read-only REST API or DB view with `modified_since`; every 15 minutes; first load last 12 months (case status: open only; emails sent: last 3 months) |
| Access | Read-only service account; secret in the vault (never email); test environment first with its test mailbox, then production after sample events pass |
| Ids | Stable PropX ids; contacts use the same id as the CRM so one customer = one person across CRM and PropX |
| Hosting | Data stays in the UAE |
| Monitoring | Integrations / Data feeds page shows PropX: last event, last sync, events today, errors; "late" when no sync > 1 h |

---

## 9. Processing rules

1. Receive → validate signature → store `propx_event` → upsert people, vendor, staff, record tables from payload.
2. Survey triggers (1–6): build `survey_instance` with the delay in section 2; at send time check caps, hours, suppression, DNCR, contact; log result.
3. Alerts (7–15): create a signal (source `propx`, type per event), env-scoped, linked to request/unit/vendor/property manager; route by escalation matrix; appear in Inbox, Problems and fixes, Close the loop.
4. Event 16: open/close `survey_suppression`; cancel queued surveys for that contact when suppression opens.
5. `repair.vendor_not_done`: alert only when `not_done_yet_count ≥ 2`; always update the KPI.
6. A later event on the same request updates the stored record (e.g. sign-off rejected then approved: round 2).
7. Survey answers link to: request / tenancy / agreement, vendor, property manager, follow-up staff, checker → reports can slice by each.
8. Low score → follow-up item for the CX team with options: call, interview (AI interview campaign), mystery-shopper scenario.

---

## 10. API (portal)

| Method | Path | Notes |
|---|---|---|
| POST | `/api/v1/integrations/propx/events` | Webhook (section 8) |
| GET | `/api/v1/maintenance/kpis?env&from&to&priority&vendor&pm` | Section 7 |
| GET | `/api/v1/maintenance/requests/{ref}` | Request with stages, waiting split, sign-offs, emails sent, survey answers |
| GET | `/api/v1/maintenance/journey?env&from&to` | Stage counts and waiting time by party |
| GET | `/api/v1/maintenance/surveys?env&code&from&to` | S1–S6 results, CSAT/CES/NPS, vendor customer score |
| GET | `/api/v1/maintenance/alerts?env&type&status` | PropX alerts 7–15 |
| GET | `/api/v1/integrations/propx/status` | Last event, last sync, errors |

Access: CX manager and CX team (all); environment managers (own environment); Maintenance page roles as today. Names and mobiles only for roles allowed to see them. Exports through the per-person export permission, audited.

---

## 11. Audit

Log: survey sent / skipped (with reason), suppression opened / closed, alert created, alert action taken, webhook secret rotated, export. Audit kinds: `PropxSurveySent`, `PropxSurveySkipped`, `PropxSuppressionChanged`, `PropxAlertCreated`, `DataExported`.

---

## 12. Frontend (to follow, after approval)

No frontend screens are built for this yet. Proposed (owner to approve before building):
1. Maintenance page: "Customer journey" tab — stages, waiting time by party, first-time fix, rework, sign-off rejection reasons, customer-kept-informed.
2. Surveys hub: S1–S6 as triggers with their questions (same editor as the call survey rule).
3. PropX alerts in Problems and fixes / Close the loop.
4. Data feeds page: PropX status row.
The backend should build the API shapes above so those screens can plug in.

---

## 13. Gaps in PropX that affect the CX data (for awareness; we do not ask PropX to change flows)

| Gap (BRD 6) | Effect on our data | Our handling |
|---|---|---|
| No property manager assigned to properties | `staff.property_manager` may be empty | Use the follow-up staff / request creator; ask Yahya (Q3) |
| Tenant's real report time not recorded (phone / WhatsApp before logging) | Customer wait time understated | Ask Yahya (Q4); show "from logging" until then |
| Clocks never pause | Breach blamed on staff when waiting on owner | Waiting-on split (7.2) |
| Link pages English only; email only; tenants without email skipped for notices | Lower reach, Arabic speakers | Our surveys bilingual, WhatsApp first |
| Overdue refund, missed AMC visit (first 7 days), late inspection shown on screen only | No alert in PropX | Events 13, 14; we alert the CX team |
| Tenant cannot dispute a deposit charge by link | Disputes recorded by staff | Use `deposit.disputed` |
| Owner not told of lease ending, late rent, legal case progress | Owner experience | S6b CSAT on being kept informed |

---

## 14. Open questions sent to Yahya

1. Can PropX send the 16 events by webhook, or should we read an events table / API?
2. Which fields in section 4 does PropX not hold today (technician name, preferred language, checker on a job)?
3. With no property manager assigned to properties, which user is the property manager on an event?
4. Is the tenant's real report time (phone or WhatsApp, before logging) kept anywhere?
5. Do PropX contacts use the same contact id as the CRM?
6. When can we have a read-only account on the test environment, and who is the technical contact?

---

## 15. Acceptance

1. A duplicate `event_id` creates nothing new.
2. `repair.signed_off` at 22:30 sends S1 at 09:00 next day; a second repair for the same tenant within 30 days sends nothing (cap) and logs `skipped_cap`.
3. A tenant with an open collection case gets no survey; queued surveys are cancelled when `status.suppress` arrives; surveys resume after `status.unsuppress`.
4. `repair.vendor_not_done` with count 1 creates no alert; count 2 creates one.
5. S1 items 3a–3d change the vendor's customer score on the Maintenance page.
6. Every KPI in section 7 is filterable by environment; an environment manager sees only their own.
7. Survey answers can be sliced by vendor, property manager, follow-up staff, checker, property and environment.
8. Each owner of a unit gets a separate S6 message.
9. A low score creates a follow-up item offering call, interview or mystery-shopper scenario.
10. Nothing is written to PropX.
