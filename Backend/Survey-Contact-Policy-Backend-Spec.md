# Survey contact policy (all products): backend spec

29 Nov 2026 · Owner: Manaf Obeidat (Delivery & CX Manager)
Frontend: `src/data/contactPolicy.ts` (policy shape, defaults, validation, store), `src/utils/contactPolicy.ts` (send decision, priority), `src/utils/contactPolicy.test.ts`, `src/pages/admin/ContactPolicy.tsx` (Admin › Survey contact rules), `src/pages/settings/SurveyCaps.tsx` (read-only summary in the Surveys hub), `src/auth/access.ts`, `src/data/auditLog.ts`
**Supersedes:** the single caps `rule_survey_csat_cap` (CSAT/CES once in 30 days per person) and `rule_survey_nps_cap` (NPS once in 90 days per person) everywhere they are used, including `Call-Survey-Rule-Backend-Spec.md` (the `capDays` check) and `PropX-Maintenance-CX-Integration-Backend-Spec.md` section 5, points 1 and 9.

---

## 0. Decisions (owner, 29 Nov)

1. **One survey engine for every product** (Real Estate, After-Sales, Property management / PropX, PSI Club, Tour Estate, PSI Events, PSI Wallet). Products send events; the CX Portal decides, sends, stores and analyses. A product may *show* the survey inside its app (in-the-moment ratings, digital steps), but the questions come from the portal's API and the answers go back to it.
2. **The old single cap is replaced by layered rules**, because a customer who uses several products must be able to be asked by each of them. The model follows Qualtrics' contact frequency rules: a global rule per person, custom rules per survey that take priority, and "allow regardless" exceptions ([Qualtrics: Contact Frequency Rules](https://www.qualtrics.com/support/iq-directory/directory-settings-tab/contact-frequency-rules/)). Industry starting points for a global window: 14–21 days typical, 15–30 days for banking, 30–60 days for retail ([Zonka: survey throttling](https://www.zonkafeedback.com/blog/what-is-survey-throttling-and-how-to-use-it)).
3. **The rules are clear and editable by the Super admin (`admin`) and the Admin (`useradmin`) only**, including the priority order. The CX side sees them read-only. Every save is audited.
4. **No single point of failure for data:** products keep an outbox and replay events after an outage; in-app surveys cache the questions and store answers locally until the portal is back; a daily reconciliation catches anything missed (section 8).

---

## 1. Policy (one record, versioned)

| Field | Default | Range | Meaning |
|---|---|---|---|
| `maxInvites` | 4 | 1–20 | Global cap: survey invitations per person, all products and channels together… |
| `windowDays` | 30 | 7–365 | …in any rolling window of this many days |
| `minGapDays` | 7 | 0–`windowDays` | At least this many days between any two counted invitations to the same person |
| `brandNpsDays` | 180 | 30–730 | PSI brand (relationship) NPS at most once in this many days |
| `queueDays` | 3 | 0–14 | A survey that lost to a higher priority waits this long for a free slot, then is dropped (never sent late) |
| `lateEventHours` | 48 | 1–168 | After an outage, a replayed event still gets its survey if the moment is within this many hours; older = dropped |
| `exemptReminders` | true | bool | Reminders of a survey already sent do not count against any cap |
| `exemptInApp` | true | bool | One-tap in-app ratings (e.g. rating each stop during a tour) do not count against the global cap or the gap |
| `recoveryAlwaysOnce` | true | bool | The re-survey after a closed complaint (close the loop) is sent once even when caps are reached |
| `products[]` | see 1.1 | | Cap per product and instrument, and sampling |
| `priorities[]` | see 1.2 | all 13 moments, no duplicates | Which survey goes when two compete, highest first |
| `version`, `updatedBy`, `updatedAt` | | | Every save = a new version; keep history |

### 1.1 Per product

| Product id | Product | CSAT/CES once in (days) | NPS once in (days) | Sample % |
|---|---|---|---|---|
| `re` | PSI Real Estate (sales and leasing) | 30 | 90 | 100 |
| `af` | After-Sales | 30 | 90 | 100 |
| `pm` | Property management and maintenance (PropX) | 30 | 90 | 100 |
| `cl` | PSI Club | 30 | 90 | 100 |
| `to` | Tour Estate | 30 | 90 | 50 |
| `ev` | PSI Events | 30 | 90 | 50 |
| `wl` | PSI Wallet | 30 | 90 | 100 |

Ranges: CSAT/CES 1–365 days, NPS 30–365 days, sample 1–100 %. New products are added here (seed row with the defaults) when they are added to Product launch.

### 1.2 Moments and default priority (highest first)

| # | Moment id | Moment | Example |
|---|---|---|---|
| 1 | `recovery_resurvey` | Re-survey after a closed complaint | Close the loop, 7–14 days after resolution |
| 2 | `nps_milestone` | NPS after a completed transaction | Deal, lease signed, handover |
| 3 | `deposit_moveout` | Move-out and deposit refund | PropX S5 |
| 4 | `owner_agreement` | Owner: management agreement | PropX S6 (start, renewal) |
| 5 | `maintenance_repair` | Repair done | PropX S1 |
| 6 | `lease_renewal` | Lease renewal | PropX S4 |
| 7 | `move_in` | Move-in | PropX S3 |
| 8 | `tour_end` | End of a tour | Tour Estate: guide, car, schedule |
| 9 | `call_survey` | After a call | AI call center CSAT + CES |
| 10 | `amc_visit` | Planned maintenance visit | PropX S2 |
| 11 | `digital_step` | After a digital step | App or website, identified users only |
| 12 | `silence_why` | "What stopped you?" | After days of silence on an enquiry |
| 13 | `brand_nps` | PSI brand NPS | Relationship survey |

Every survey template / trigger in the engine carries `product`, `instrument` (`csat_ces` | `nps`) and `moment`. A new moment is added to this list (end of the list by default) by a developer; its position is then set by the admins.

---

## 2. Send decision (same as `utils/contactPolicy.ts`, checked at **send time**, not only at trigger time)

For candidate *c* (product, instrument, moment, kind) and the person's invitation history:

1. `moment = recovery_resurvey` and `recoveryAlwaysOnce` → **send** (once per closed complaint).
2. Sampling: `hash(event_id) mod 100 ≥ samplePct` of the product → **skip `sampled_out`** (deterministic, so a replayed event gives the same answer).
3. Counted history = invitations minus reminders (if `exemptReminders`) minus in-app ratings (if `exemptInApp`). If *c* is itself an exempt in-app rating, skip steps 4–5.
4. Global cap: counted invitations in the last `windowDays` ≥ `maxInvites` → **skip `global_cap`**.
5. Gap: now − last counted invitation < `minGapDays` → **skip `min_gap`**.
6. `moment = brand_nps`: any brand NPS within `brandNpsDays` → **skip `brand_nps_cap`**; else send.
7. Product cap: any invitation from the same product and instrument (excluding recovery re-surveys) within the product's days (`csatCesDays` or `npsDays`) → **skip `product_cap`**.
8. Otherwise **send**.

Then the existing checks still apply after the policy: send window (09:00–21:00 Gulf time), suppression (collection, legal, eviction, violation), DNCR, contact available, language, channel order.

**Person identity:** one person = one CRM contact id across products (PropX, Club, Wallet, Tour Estate must send the same id or a mapping). Caps are per person, not per phone number or per product account.

### 2.1 Competition and the queue

- Candidates for the same person that are due in the same run are sorted by `priorities`; the first that passes section 2 is sent; the others go to the queue.
- Queued candidates are re-tried each run until they pass or `queueDays` is over → dropped with reason `queue_expired`.
- A candidate whose moment is older than `lateEventHours` when first processed → dropped with reason `late_event`.

### 2.2 Logging

`survey_send_log` per candidate: person, product, instrument, moment, event_id, decision, reason (`sent`, `sampled_out`, `global_cap`, `min_gap`, `product_cap`, `brand_nps_cap`, `queue_expired`, `late_event`, `suppressed`, `dncr`, `no_contact`, `outside_hours_queued`), policy version used, time. Reporting: skips by reason and product, so the admins see the effect of the numbers they set.

---

## 3. Data model

| Table | Fields |
|---|---|
| `contact_policy` | `version` (PK), all fields of section 1 except arrays, `updated_by`, `updated_at`, `is_current` |
| `contact_policy_product` | `version`, `product`, `csat_ces_days`, `nps_days`, `sample_pct` |
| `contact_policy_priority` | `version`, `rank`, `moment` |
| `survey_moment` | `id`, `name_en`, `name_ar`, `example_en`, `example_ar` (seed: section 1.2) |
| `survey_invitation` | `id`, `contact_id`, `product`, `instrument`, `moment`, `kind` (`invite` / `reminder` / `in_app`), `event_id`, `sent_at`, `channel` |
| `survey_queue` | `contact_id`, candidate fields, `due_at`, `expires_at`, `attempts` |
| `survey_send_log` | section 2.2 |

Every survey template / trigger gets `product`, `instrument`, `moment` (migration: Real Estate CSAT/CES/NPS triggers, call survey (`call_survey`, product `re` unless the call belongs to another product), "What stopped you?" (`silence_why`), PropX S1–S6, Tour Estate, Club, Wallet when they launch).

---

## 4. API

| Method | Path | Who | Notes |
|---|---|---|---|
| GET | `/api/v1/surveys/contact-policy` | All signed-in roles that see the Surveys hub | Current policy (read-only for CX) |
| PUT | `/api/v1/surveys/contact-policy` | `admin`, `useradmin` only | Full policy; validated as section 1 ranges; creates a new version; audit |
| GET | `/api/v1/surveys/contact-policy/versions` | `admin`, `useradmin` | History with who and when |
| POST | `/api/v1/surveys/contact-policy/preview` | `admin`, `useradmin` | Optional: apply a draft to the last 30 days of candidates and return how many would be sent / skipped by reason |
| GET | `/api/v1/surveys/send-log?product&reason&from&to` | CX manager, admins | Skips and sends |
| GET | `/api/v1/surveys/definitions/{product}/{moment}` | Product apps (service account) | Questions for in-app rendering; cacheable (ETag) |
| POST | `/api/v1/surveys/answers` | Product apps (service account) | In-app answers, idempotent on `answer_id`; accepts late uploads (section 8) |

Access is enforced server-side: `/admin/contact-rules` and the PUT are 403 for every role except `admin` and `useradmin`.

---

## 5. Audit

Audit kind **`ContactPolicyChanged`** (frontend `contact_policy_changed`, group "admin") on every save, with a readable diff: changed numbers (old → new), changed product rows, and the new priority order. Example detail: `maxInvites: 4 → 5; to: CSAT/CES 30d, NPS 90d, sample 40%; priorities: recovery_resurvey > nps_milestone > …`.

---

## 6. Frontend behaviour (built, to match)

- **Admin › Survey contact rules** (`/admin/contact-rules`), menu under the admin group, icon Timer. Four cards:
  1. Global cap per person: invitations at most N in D days; minimum gap; PSI brand NPS days.
  2. Per product: table of products × CSAT/CES days, NPS days, sample %.
  3. Priority when two surveys compete: ordered list with move up / move down.
  4. Exemptions, waiting and late events: three switches (reminders, in-app ratings, recovery re-survey), queue days, late-event hours.
  - Save / Cancel / Back to defaults; out-of-range values are marked and block saving; last saved time shown.
  - Editable by `admin` and `useradmin`; every other role cannot open the page (redirected).
- **Surveys hub › "How often we ask"**: read-only summary of the policy for the CX side ("set by the Super admin and the Admin"); only "What stopped you?" (`rule_silence_why`) stays editable there by the CX manager. `rule_survey_nps_cap` and `rule_survey_csat_cap` are no longer shown or used.

---

## 7. Migration

1. Create policy version 1 with the defaults of section 1.
2. Drop the use of `rule_survey_csat_cap` and `rule_survey_nps_cap` in the survey engine and in the call survey rule (`decideCallSurvey`'s `capDays` becomes the policy decision with product `re` / moment `call_survey`); keep the rule rows for history, marked deprecated.
3. Backfill `survey_invitation` from sent surveys (last 365 days) with product, instrument, moment, so caps work from day one.
4. Tag existing triggers with product / instrument / moment (section 3).

---

## 8. Reliability (single point of failure)

| Risk | Design |
|---|---|
| Portal down: events not received | Each product writes events to its own **outbox** table first and retries delivery with the same `event_id`; on recovery all events are replayed. Section 2.1: moments older than `lateEventHours` are dropped, not surveyed late. |
| Portal down: in-app survey | The app caches the survey definitions (GET definitions, ETag) and stores answers locally; it uploads them when the portal is back (`POST /answers`, idempotent). |
| An event never sent | **Daily reconciliation** per product: completed moments in the product (trips ended, repairs signed off, deals closed…) vs events received; gaps raise an alert on the Data feeds page and are replayed. |
| Portal internal failure | Events land in a durable queue before processing; at least two instances; health and lag shown on Data feeds; alert when no event for a product for longer than normal. |
| Duplicate events | Idempotent on `event_id`; sampling is deterministic by `event_id`. |

---

## 9. Acceptance

1. A customer asked by Real Estate (25 days ago), PropX (17 days ago) and Club (9 days ago) can still be asked by Tour Estate today (3 counted in 30 days < 4; gap ≥ 7).
2. With 4 counted invitations in 30 days, a 5th is skipped `global_cap`.
3. An invitation 3 days after the previous one is skipped `min_gap`.
4. A second PropX CSAT within 30 days is skipped `product_cap`; a PropX NPS in the same period is allowed.
5. Reminders and in-app ratings do not count.
6. The recovery re-survey goes even when every cap is reached, once per closed complaint.
7. Tour Estate at 50 % sampling surveys about half of ended tours, and a replayed event gets the same decision.
8. Two candidates due together: the higher priority is sent, the other is queued and dropped after `queueDays`.
9. A replayed event older than `lateEventHours` is dropped `late_event`.
10. Only `admin` and `useradmin` can change the policy (UI and API); each save creates a version and a `ContactPolicyChanged` audit entry with the diff.
11. The CX manager sees the policy read-only in the Surveys hub and can still change "What stopped you?".
