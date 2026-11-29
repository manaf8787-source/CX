# Mystery shopper: checklist builder, delivery and access (backend specification)

**Owner:** Manaf Obeidat (Delivery & CX Manager). **Agreed:** 29 November 2026. **Status:** frontend built on sample data; backend to build.
**Extends:** `PSI-CX-Mystery-Shopper-Workflow-Backend-Spec.md` (the existing visit workflow). The three checklists that came with the portal stay as they are.

**Frontend:**

- Settings → Mystery shopper → **Checklists**: the section "Checklists built in the portal".
- Settings → Mystery shopper → **Scenarios** (its own tab): the scenarios that came with the portal, and "Scenarios built in the portal" with the **New scenario** button.
- Settings → Mystery shopper → **Distribution**: delivery options.
- The shopper's **My tasks**.
- Users and access: a **Mystery shopper** column.

**Contract files:**

- `src/data/msBuilder.ts`: shapes, statuses, channels, delivery modes.
- `src/utils/msDynamic.ts`: visibility, scoring and validation. Tests in `msDynamic.test.ts`.
- `src/components/mysteryShopper/*`: builder, list, dynamic form.
- `src/data/users.ts` (`msAccess`, `hasMsAccess`) and `src/auth/grants.ts`: per-person access.

## 1. What was decided

1. **Dynamic checklists.**
   - Each question has a weight and a score.
   - Questions can depend on an earlier answer.
   - Seven answer types: one choice, checklist (several choices), drop-down, yes/no, rating 1–5, free text, file attachment.
2. **Approval.**
   - The **CX team** creates drafts and sends them for approval.
   - The **CX manager** approves and publishes, or sends a draft back with a note. The CX manager can also create and publish directly.
3. **Versions.** Editing a published checklist creates a new version. Publishing it retires the previous version. Visits already sent or done keep the version they were sent with, so past results never change.
4. **Scenarios** are created the same way, per channel, with the same approval.
5. **Delivery to the shopper:**
   - WhatsApp, filled in the chat (Meta template + WhatsApp Flow)
   - WhatsApp link to the portal (Meta template)
   - SMS link
   - Email link
   - Portal access (the shopper signs in and finds the task)
6. **Access to Mystery shopper is per person.**
   - On for the CX side by default.
   - The CX manager (or the Super admin) can give it to anyone, for example the Internal Audit and Marketing Lead or another team member, and can take it from a CX team member.
   - The CX manager always has it. A shopper sees only their own tasks.

## 2. Data model

### 2.1 `ms_checklist` (one row per version)

| Field | Type | Notes |
|---|---|---|
| `id` | string | Per version |
| `family_id` | string | Same for all versions of one checklist |
| `version` | int | 1, 2, 3… |
| `name_en`, `name_ar` | string | At least one required |
| `product` | `re` \| `af` | |
| `channel` | `digital` \| `phone` \| `branch` \| `email` \| `app` \| `viewing` | The channel being tested |
| `status` | `draft` \| `pending` \| `published` \| `sent_back` \| `retired` | |
| `created_by`, `created_at` | | |
| `submitted_by`, `submitted_at` | | When sent for approval |
| `decided_by`, `decided_at`, `note` | | Approval or send-back; the note is required on send-back |
| `questions` | JSON or child table | Section 2.2, in display order |

**Rules:**

- Only one `published` version per family at a time.
- A published or retired version is never edited. Editing creates a new draft with `version + 1`.
- Visits store `checklist_id` (the version), not the family.

### 2.2 `ms_question`

| Field | Type | Notes |
|---|---|---|
| `id` | string | Stable inside the version |
| `position` | int | Order |
| `text_en`, `text_ar` | string | At least one |
| `type` | `single` \| `multi` \| `dropdown` \| `yesno` \| `rating` \| `text` \| `file` | |
| `options` | list of `{id, label_en, label_ar, score 0..100, fails bool}` | Only for single, multi and dropdown; at least 2 |
| `weight` | int 0..100 | Share of the checklist score. 0 means not scored. Text and file questions are never scored |
| `critical` | bool | Only on scorable types |
| `required` | bool | |
| `show_if` | `{question_id, option_ids[]}` or null | The parent must be an **earlier** question of type yes/no (`yes`, `no`) or with options |
| `accept` | list of `photo` \| `document` \| `audio` | File questions only |
| `standard_id` | string, optional | Link to the standards register |

### 2.3 `ms_scenario` (built in the portal)

| Field | Notes |
|---|---|
| `id`, `title_en/ar`, `tests_en/ar` | What the shopper plays out and what it tests |
| `channel` | Same list as checklists; Distribution can filter scenarios by the checklist's channel |
| `status` | `pending` → `published` (approval as above); `draft`/`sent_back` as for checklists |
| `created_by`, `decided_by`, `note` | |

### 2.4 `ms_assignment` (existing, two new fields)

| Field | Notes |
|---|---|
| `delivery` | `wa_flow` \| `wa_link` \| `sms_link` \| `email_link` \| `portal` |
| `checklist_id` | Now the version id; may point to a built checklist |
| `access_token` | Single-use, signed token for the link modes, valid until `due_at` + 2 days |

### 2.5 `ms_answer` (one row per answered question)

`assignment_id`, `question_id`, `value` (an option id, a list of option ids, `yes`/`no`, 1–5, text, or a list of file ids), `answered_at`.

Files go to private storage (P9 in the requirements). Store file id, name, type, size, and a scan result. Never put a public URL in the database.

### 2.6 `user.ms_access` (per-person access)

- `null`: the role's default. On for `cxteam`, off for everyone else.
- `true` or `false`: set by the CX manager or the Super admin.
- `cxmgr` always has access. `shopper` uses its own task page.
- Every change is written to the audit log (who, for whom, on or off).

## 3. Rules the backend must run (same as `utils/msDynamic.ts`)

### 3.1 Visibility

A question is shown when it has no `show_if`, or when its parent is shown **and** the parent's answer is one of `option_ids`. This is applied recursively.

Hidden questions:

- are never required
- never count in the score
- are dropped from the stored answers if they were answered before a change hid them

### 3.2 Score

- For each **visible** question that has a weight and an answer, the answer's share is:
  - yes = 1, no = 0
  - rating = (n − 1) ÷ 4
  - one choice / drop-down = option score ÷ 100
  - checklist = sum of the ticked options' scores, capped at 100, ÷ 100
- **Score** = round(100 × Σ(weight × share) ÷ Σ(weight of the answered, visible, weighted questions)).
- No such answer means no score (null).
- **Critical failure** (a critical question answered with):
  - "no"
  - a rating of 1 or 2
  - an option marked `fails`
- Severity uses the existing rule: under 60% is at least medium; any critical failure is critical.

### 3.3 Validation (on send-for-approval and publish; drafts are saved as they are)

- A name is set, and there is at least one question.
- Weights of scored questions add up to **100**.
- Every question has text. Choice questions have at least 2 answers.
- `show_if` points to an earlier question, and at least one answer is chosen.
- Option scores are 0 to 100.

The backend re-validates on publish and rejects with the list of problems. The frontend shows the same list.

### 3.4 Submit (shopper)

- Required visible questions must be answered.
- The backend recomputes score and critical failures from the stored answers. It never trusts a score sent by the page.
- Status goes to `submitted`, then into the existing review flow.

## 4. Approval flow and permissions

| Action | CX team | CX manager | Others with access |
|---|---|---|---|
| Create, copy, edit a draft | Yes | Yes | Yes (as CX team) |
| Send for approval | Yes | – | Yes |
| Approve and publish / publish directly | No | Yes | No |
| Send back with a note | No | Yes | No |
| New version of a published checklist | Yes (draft) | Yes | Yes (draft) |
| Distribute tasks, review visits | Yes | Yes | Yes |
| Shopper cases tab | Yes | Yes | No |
| Give or take Mystery shopper access | No | Yes | No (Super admin also can) |

**Endpoints (sketch):**

- `POST /ms/checklists` (draft), `PUT /ms/checklists/{id}` (draft or sent back only)
- `POST /ms/checklists/{id}/submit`
- `POST /ms/checklists/{id}/publish` (CX manager)
- `POST /ms/checklists/{id}/send-back {note}` (CX manager)
- `POST /ms/checklists/{id}/new-version`
- `POST /ms/checklists/copy-from/{builtin_or_built_id}`
- `GET /ms/checklists?status=`
- Scenarios: the same set.
- `PUT /users/{id}/ms-access {on}` (CX manager or Super admin)

**Notifications:**

- The CX manager is told when a checklist or scenario waits for approval.
- The writer is told when it is published or sent back, with the note.

**Audit log:** create, submit, publish, send back, new version, access given or removed.

## 5. Delivery

| Mode | What happens | Needs |
|---|---|---|
| `wa_flow` | A Meta-approved WhatsApp template invites the shopper, then a **WhatsApp Flow** shows the questions in the chat and returns the answers by webhook | WhatsApp Business API (Meta, integration 1), one template per language, a Flow generated from the checklist |
| `wa_link` | A WhatsApp template with a button that opens the portal's task page (token link) | Template with a URL button |
| `sms_link` | SMS with the token link | SMS provider and sender name (P7) |
| `email_link` | Email with the token link | Sender mailbox (P7) |
| `portal` | No message; the task appears in the shopper's My tasks after sign-in | Shopper sign-in (email or mobile + one-time code) |

**WhatsApp Flow generation:** the backend turns a published checklist version into a Flow definition.

| Question type | Flow element |
|---|---|
| One choice | RadioButtonsGroup |
| Checklist | CheckboxGroup |
| Drop-down | Dropdown |
| Yes/No | RadioButtonsGroup |
| Rating | RadioButtonsGroup 1–5 |
| Free text | TextArea |
| File | PhotoPicker / DocumentPicker |

- `show_if` becomes conditional screens or `visible` expressions.
- If a checklist uses something the Flow cannot show (for example an audio file), `wa_flow` is not offered for it, and the page falls back to `wa_link`.

**Token link page:** the same dynamic form as the builder preview. It needs no sign-in and is bound to one assignment. Answers save as the shopper goes, so they can come back to it until submitted.

**Privacy and limits:**

- Shoppers are contacted only through these channels with consent on file. The DNCR rule does not apply because shoppers are contracted.
- Files: at most 10 per question and 20 MB each; images and PDFs; audio only when the question allows it.

## 6. Access rule (per person)

- **Page check:** `hasMsAccess(user)` = role is `cxmgr`, or `shopper` (own tasks only), or `user.ms_access ?? (role == 'cxteam')`. The API enforces the same check on every Mystery shopper endpoint.
- **Users and access:**
  - The Mystery shopper column is editable by the CX manager and the Super admin.
  - It is fixed for the CX manager, shoppers and admins.
  - It is locked for disabled users.

## 7. Needed before going live

- Meta: WhatsApp templates for the shopper invitation (Arabic and English) and permission to publish Flows on PSI's WhatsApp Business account.
- SMS sender and email sender (P7).
- Private file storage with virus scanning (P9).
- Legal: consent wording for shoppers, retention of answers and files.

## 8. Acceptance tests

The cases in `src/utils/msDynamic.test.ts` must also pass against the backend:

- A question shows only after the answer it depends on.
- Score by weight and share. A critical "no" counts as a critical failure, and a required hidden-then-shown question is reported as missing.
- The score is rescaled over the answered questions.
- Validation catches weights not adding to 100 and a condition on a later question.

Plus:

- Publishing retires the previous version.
- A visit keeps its version.
- A CX team member cannot publish.
- A person without access gets 403 on every Mystery shopper endpoint.
