import { useSyncExternalStore } from 'react'
import type { Bi, EnvId } from '../types'
import { seededRandom, intBetween, pick } from '../utils/random'
import { sharedStorage } from '../api/sharedStorage'
import { apiEnabled } from '../api/config'
import { boot } from '../api/collections'
import { api } from '../api/client'

/**
 * HR operations SLAs and KPIs, set in the portal (29 Nov, owner): Odoo has no SLAs, so HR (and the people HR allows) add, change or
 * switch off a rule here, with no developer: a name, an area, the event that starts the clock and the one that stops it (both read
 * from Odoo's status history), the target in working days or hours, the environments it applies to, an optional filter, and an amber
 * line. The portal reads the Odoo events and works out by itself which records met each rule and which breached it.
 *
 * Prototype: rules in this browser's localStorage over the defaults; sample records with their event dates.
 */
export type SlaArea = 'ivr' | 'recruitment' | 'onboarding' | 'exit' | 'requests'
export const AREA_LABEL: Record<SlaArea, Bi> = {
  ivr: { en: 'IVR / AI requests', ar: 'طلبات IVR والذكاء الاصطناعي' },
  recruitment: { en: 'Recruitment', ar: 'التوظيف' },
  onboarding: { en: 'Onboarding', ar: 'التعيين والتهيئة' },
  exit: { en: 'Exit', ar: 'إنهاء الخدمة' },
  requests: { en: 'HR requests', ar: 'طلبات الموارد البشرية' },
}

/** Events the portal can read from Odoo, per area (status changes and dates on the record). */
export const EVENTS: Record<SlaArea, { id: string; label: Bi; odoo: string }[]> = {
  ivr: [
    {
      id: 'received',
      label: { en: 'Call received (HR option)', ar: 'استلام المكالمة (خيار الموارد البشرية)' },
      odoo: 'time the request was left through the IVR or the AI line',
    },
    { id: 'first_attempt', label: { en: 'First callback attempt', ar: 'أول محاولة اتصال' }, odoo: 'first callback attempt time' },
    { id: 'reached', label: { en: 'Caller reached', ar: 'الوصول إلى المتصل' }, odoo: 'first successful callback time' },
    { id: 'closed', label: { en: 'Request closed', ar: 'إغلاق الطلب' }, odoo: 'IVR record status → closed' },
  ],
  recruitment: [
    { id: 'vacancy_approved', label: { en: 'Vacancy approved', ar: 'اعتماد الشاغر' }, odoo: 'hr.job vacancy approval date' },
    { id: 'applied', label: { en: 'Application received', ar: 'استلام الطلب' }, odoo: 'hr.applicant create_date' },
    { id: 'screening', label: { en: 'Entered screening', ar: 'دخول الفرز' }, odoo: 'hr.applicant stage_id → Screening' },
    { id: 'interview', label: { en: 'Entered interview', ar: 'دخول المقابلة' }, odoo: 'hr.applicant stage_id → Interview' },
    { id: 'offer', label: { en: 'Offer made', ar: 'تقديم العرض' }, odoo: 'hr.applicant stage_id → Offer' },
    { id: 'hired', label: { en: 'Offer accepted (hired)', ar: 'قبول العرض (تعيين)' }, odoo: 'hr.applicant stage_id → hired stage' },
  ],
  onboarding: [
    { id: 'joined', label: { en: 'Joined', ar: 'المباشرة' }, odoo: 'hr.employee first_contract_date' },
    { id: 'accounts_ready', label: { en: 'System accounts ready', ar: 'جاهزية حسابات الأنظمة' }, odoo: 'onboarding activity "Accounts" done' },
    { id: 'documents_complete', label: { en: 'Documents complete', ar: 'اكتمال المستندات' }, odoo: 'mandatory documents uploaded' },
    { id: 'onboarding_done', label: { en: 'Onboarding plan done', ar: 'اكتمال خطة التهيئة' }, odoo: 'last onboarding activity done' },
  ],
  exit: [
    { id: 'resigned', label: { en: 'Resignation submitted', ar: 'تقديم الاستقالة' }, odoo: 'resignation request create date' },
    { id: 'last_day', label: { en: 'Last working day', ar: 'آخر يوم عمل' }, odoo: 'hr.employee departure_date' },
    {
      id: 'access_removed',
      label: { en: 'Access removed (CRM, My Leads, Avaya)', ar: 'إلغاء الصلاحيات (CRM، My Leads، Avaya)' },
      odoo: 'exit activity "Access" done',
    },
    { id: 'exit_done', label: { en: 'Exit plan done', ar: 'اكتمال خطة إنهاء الخدمة' }, odoo: 'last exit activity done' },
  ],
  requests: [
    { id: 'submitted', label: { en: 'Submitted', ar: 'تقديم الطلب' }, odoo: 'request create date' },
    { id: 'approved', label: { en: 'Approved', ar: 'الموافقة' }, odoo: 'request status → approved' },
    { id: 'closed', label: { en: 'Closed (delivered)', ar: 'الإغلاق (التسليم)' }, odoo: 'request status → done' },
  ],
}
export const eventLabel = (area: SlaArea, id: string) => EVENTS[area].find((e) => e.id === id)?.label ?? { en: id, ar: id }

export const REQUEST_TYPES: { id: string; label: Bi }[] = [
  { id: 'salary_certificate', label: { en: 'Salary certificate', ar: 'شهادة راتب' } },
  { id: 'letter', label: { en: 'Letter (NOC, experience)', ar: 'خطاب (عدم ممانعة، خبرة)' } },
  { id: 'visa', label: { en: 'Visa or residency', ar: 'تأشيرة أو إقامة' } },
  { id: 'leave', label: { en: 'Leave', ar: 'إجازة' } },
  { id: 'attendance', label: { en: 'Attendance adjustment', ar: 'تعديل الحضور' } },
]

export type SlaUnit = 'working_days' | 'hours'
export interface SlaRule {
  id: string
  name: Bi
  area: SlaArea
  startEvent: string
  endEvent: string
  target: number
  unit: SlaUnit
  /** Amber from this share of the target, %. */
  warnPct: number
  /** Empty = every environment. */
  envs: EnvId[]
  /** HR requests: only these request types (empty = all). */
  requestTypes: string[]
  active: boolean
  /** Changed by, for the audit trail. */
  updatedBy?: string
}

export const DEFAULT_RULES: SlaRule[] = [
  {
    id: 'sla-ivr',
    name: { en: 'IVR callback', ar: 'معاودة الاتصال لطلبات IVR' },
    area: 'ivr',
    startEvent: 'received',
    endEvent: 'reached',
    target: 4,
    unit: 'hours',
    warnPct: 75,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-ivr-close',
    name: { en: 'IVR request closed', ar: 'إغلاق طلب IVR' },
    area: 'ivr',
    startEvent: 'received',
    endEvent: 'closed',
    target: 3,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-tth',
    name: { en: 'Time to hire', ar: 'وقت التوظيف' },
    area: 'recruitment',
    startEvent: 'applied',
    endEvent: 'hired',
    target: 30,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-ttf',
    name: { en: 'Time to fill', ar: 'وقت شغل الشاغر' },
    area: 'recruitment',
    startEvent: 'vacancy_approved',
    endEvent: 'hired',
    target: 45,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-scr',
    name: { en: 'Screening done', ar: 'إنهاء الفرز' },
    area: 'recruitment',
    startEvent: 'applied',
    endEvent: 'interview',
    target: 5,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-acc',
    name: { en: 'Accounts ready for a new joiner', ar: 'جاهزية الحسابات للموظف الجديد' },
    area: 'onboarding',
    startEvent: 'joined',
    endEvent: 'accounts_ready',
    target: 1,
    unit: 'working_days',
    warnPct: 100,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-onb',
    name: { en: 'Onboarding complete', ar: 'اكتمال التهيئة' },
    area: 'onboarding',
    startEvent: 'joined',
    endEvent: 'onboarding_done',
    target: 10,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-acr',
    name: { en: 'Access removed on the last day', ar: 'إلغاء الصلاحيات في آخر يوم' },
    area: 'exit',
    startEvent: 'last_day',
    endEvent: 'access_removed',
    target: 8,
    unit: 'hours',
    warnPct: 75,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-ext',
    name: { en: 'Exit complete', ar: 'اكتمال إنهاء الخدمة' },
    area: 'exit',
    startEvent: 'resigned',
    endEvent: 'exit_done',
    target: 35,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: [],
    active: true,
  },
  {
    id: 'sla-sal',
    name: { en: 'Salary certificate delivered', ar: 'تسليم شهادة الراتب' },
    area: 'requests',
    startEvent: 'submitted',
    endEvent: 'closed',
    target: 2,
    unit: 'working_days',
    warnPct: 50,
    envs: [],
    requestTypes: ['salary_certificate', 'letter'],
    active: true,
  },
  {
    id: 'sla-visa',
    name: { en: 'Visa or residency processed', ar: 'معالجة التأشيرة أو الإقامة' },
    area: 'requests',
    startEvent: 'submitted',
    endEvent: 'closed',
    target: 10,
    unit: 'working_days',
    warnPct: 80,
    envs: [],
    requestTypes: ['visa'],
    active: true,
  },
]

/** 30 Nov: a rule as the server keeps it (GET /hr/sla/rules): the names in two fields, a version and who changed it last. */
export interface ServerSlaRule {
  id: string
  nameEn: string
  nameAr: string
  area: SlaArea
  startEvent: string
  endEvent: string
  target: number
  unit: SlaUnit
  warnPct: number
  envs: EnvId[]
  requestTypes: string[]
  active: boolean
  updatedBy?: string
  version?: number
}

export const slaRuleFromServer = (r: ServerSlaRule): SlaRule => ({
  id: r.id,
  name: { en: r.nameEn, ar: r.nameAr },
  area: r.area,
  startEvent: r.startEvent,
  endEvent: r.endEvent,
  target: r.target,
  unit: r.unit,
  warnPct: r.warnPct,
  envs: r.envs ?? [],
  requestTypes: r.requestTypes ?? [],
  active: r.active,
  ...(r.updatedBy ? { updatedBy: r.updatedBy } : {}),
})

const toServer = (r: SlaRule) => ({
  nameEn: r.name.en,
  nameAr: r.name.ar,
  area: r.area,
  startEvent: r.startEvent,
  endEvent: r.endEvent,
  target: r.target,
  unit: r.unit,
  warnPct: r.warnPct,
  envs: r.envs,
  requestTypes: r.area === 'requests' ? r.requestTypes : [],
  active: r.active,
})

const KEY = 'psicx.hrSlaRules'
function read(): SlaRule[] {
  // 30 Nov: with the backend on, the rules are the server's (the engine measures with them); it starts with the same eleven defaults
  if (apiEnabled) return boot.hrSlaRules ? (boot.hrSlaRules as ServerSlaRule[]).map(slaRuleFromServer) : DEFAULT_RULES
  try {
    const raw = sharedStorage.getItem(KEY)
    if (raw) return JSON.parse(raw) as SlaRule[]
  } catch {
    /* storage unavailable */
  }
  return DEFAULT_RULES
}
let rules = read()
// with the backend on, this file can be loaded before sign-in finishes: the server's rules are read once they are there
let fromServer = !apiEnabled
function current(): SlaRule[] {
  if (!fromServer && boot.signedIn) {
    fromServer = true
    rules = read()
  }
  return rules
}
const listeners = new Set<() => void>()
const subscribe = (l: () => void) => {
  listeners.add(l)
  return () => listeners.delete(l)
}
export function useSlaRules(): SlaRule[] {
  return useSyncExternalStore(subscribe, current, current)
}
function keepRule(saved: SlaRule) {
  current()
  rules = rules.some((x) => x.id === saved.id) ? rules.map((x) => (x.id === saved.id ? saved : x)) : [...rules, saved]
  if (apiEnabled && Array.isArray(boot.hrSlaRules)) {
    const list = boot.hrSlaRules as ServerSlaRule[]
    const i = list.findIndex((x) => x.id === saved.id)
    const row = { ...toServer(saved), id: saved.id, updatedBy: saved.updatedBy }
    if (i >= 0) list[i] = row
    else list.push(row)
  }
  listeners.forEach((l) => l())
}

/**
 * Adds or changes one rule. With the backend on it waits for the server, which checks the rule (events of the area, target, amber line),
 * gives a new rule its id, re-measures every record and logs it; a refusal rejects with the server's message. Resolves with the saved rule.
 */
export async function saveSlaRule(r: SlaRule): Promise<SlaRule> {
  const exists = current().some((x) => x.id === r.id)
  if (!apiEnabled) {
    saveSlaRules(exists ? rules.map((x) => (x.id === r.id ? r : x)) : [...rules, r])
    return r
  }
  const saved = slaRuleFromServer(
    exists
      ? await api.put<ServerSlaRule>(`/hr/sla/rules/${encodeURIComponent(r.id)}`, toServer(r))
      : await api.post<ServerSlaRule>('/hr/sla/rules', toServer(r)),
  )
  keepRule(saved)
  return saved
}

/** Switches a rule on or off (its history is kept). With the backend on it waits for the server. */
export async function switchSlaRule(r: SlaRule, active: boolean): Promise<void> {
  if (!apiEnabled) {
    saveSlaRules(rules.map((x) => (x.id === r.id ? { ...x, active } : x)))
    return
  }
  keepRule(slaRuleFromServer(await api.patch<ServerSlaRule>(`/hr/sla/rules/${encodeURIComponent(r.id)}/active`, { active })))
}

export function saveSlaRules(next: SlaRule[]) {
  rules = next
  try {
    sharedStorage.setItem(KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}

/** One Odoo record with the dates of its events (sample). */
export interface SlaRecord {
  id: string
  area: SlaArea
  envId: EnvId
  /** Request type for HR requests. */
  type?: string
  /** Event id → ISO date and time. A missing event has not happened yet. `cancelled`: refused, withdrawn or cancelled in Odoo. */
  events: Record<string, string>
}

const ENVS: EnvId[] = ['dub', 'auh', 'ast', 'ai']
const NOW = Date.parse('2026-11-29T06:40:00Z')
const DAY = 86_400_000
export const SLA_NOW = NOW

function chain(rng: () => number, start: number, steps: [string, number, number][], stopChance: number): Record<string, string> {
  const ev: Record<string, string> = {}
  let t = start
  for (let i = 0; i < steps.length; i++) {
    const [id, lo, hi] = steps[i]
    if (i > 0 && rng() < stopChance) {
      // refused, withdrawn or cancelled: closed in Odoo without reaching the end
      if (t + DAY < NOW) ev.cancelled = new Date(t + DAY).toISOString()
      break
    }
    t += (i === 0 ? 0 : intBetween(rng, lo, hi)) * (lo < 1 && hi < 1 ? 1 : DAY) + (i === 0 ? 0 : intBetween(rng, 0, 8) * 3_600_000)
    if (t > NOW) break
    ev[id] = new Date(t).toISOString()
  }
  return ev
}

function build(): SlaRecord[] {
  const rng = seededRandom(29_2026)
  const out: SlaRecord[] = []
  for (let i = 0; i < 140; i++) {
    const start = NOW - intBetween(rng, 0, 60) * DAY - intBetween(rng, 0, 8) * 3_600_000
    const ev: Record<string, string> = { received: new Date(start).toISOString() }
    const first = start + (rng() < 0.8 ? intBetween(rng, 1, 3) : intBetween(rng, 5, 30)) * 3_600_000
    if (first < NOW) {
      ev.first_attempt = new Date(first).toISOString()
      const reached = first + (rng() < 0.7 ? 0 : intBetween(rng, 1, 20)) * 3_600_000
      if (reached < NOW && rng() > 0.05) ev.reached = new Date(reached).toISOString()
      const closed = reached + intBetween(rng, 0, 5) * DAY
      if (ev.reached && closed < NOW) ev.closed = new Date(closed).toISOString()
    }
    out.push({ id: `IVR-${2000 + i}`, area: 'ivr', envId: pick(rng, ENVS), events: ev })
  }
  for (let i = 0; i < 160; i++) {
    const start = NOW - intBetween(rng, 5, 120) * DAY
    const ev = chain(
      rng,
      start,
      [
        ['vacancy_approved', 0, 0],
        ['applied', 2, 15],
        ['screening', 1, 4],
        ['interview', 2, 9],
        ['offer', 3, 12],
        ['hired', 2, 14],
      ],
      0.12,
    )
    out.push({ id: `APP-${3000 + i}`, area: 'recruitment', envId: pick(rng, ENVS), events: ev })
  }
  for (let i = 0; i < 70; i++) {
    const start = NOW - intBetween(rng, 3, 90) * DAY
    const ev: Record<string, string> = { joined: new Date(start).toISOString() }
    const acc = start + (rng() < 0.75 ? intBetween(rng, 2, 20) : intBetween(rng, 26, 80)) * 3_600_000
    if (acc < NOW) ev.accounts_ready = new Date(acc).toISOString()
    const docs = start + intBetween(rng, 1, 15) * DAY
    if (docs < NOW) ev.documents_complete = new Date(docs).toISOString()
    const done = start + intBetween(rng, 6, 22) * DAY
    if (done < NOW && rng() > 0.1) ev.onboarding_done = new Date(done).toISOString()
    out.push({ id: `ONB-${4000 + i}`, area: 'onboarding', envId: pick(rng, ENVS), events: ev })
  }
  for (let i = 0; i < 45; i++) {
    const start = NOW - intBetween(rng, 10, 120) * DAY
    const ev: Record<string, string> = { resigned: new Date(start).toISOString() }
    const last = start + 30 * DAY
    if (last < NOW) {
      ev.last_day = new Date(last).toISOString()
      const acc = last + (rng() < 0.6 ? intBetween(rng, 1, 8) : intBetween(rng, 10, 96)) * 3_600_000
      if (acc < NOW) ev.access_removed = new Date(acc).toISOString()
      const done = last + intBetween(rng, 1, 12) * DAY
      if (done < NOW) ev.exit_done = new Date(done).toISOString()
    }
    out.push({ id: `EXT-${5000 + i}`, area: 'exit', envId: pick(rng, ENVS), events: ev })
  }
  for (let i = 0; i < 220; i++) {
    const start = NOW - intBetween(rng, 0, 60) * DAY
    const type = pick(rng, REQUEST_TYPES).id
    const slow = type === 'visa' ? 3 : 1
    const ev = chain(
      rng,
      start,
      [
        ['submitted', 0, 0],
        ['approved', 0, 2 * slow],
        ['closed', 0, 4 * slow],
      ],
      0.08,
    )
    out.push({ id: `REQ-${6000 + i}`, area: 'requests', envId: pick(rng, ENVS), type, events: ev })
  }
  return out
}

export const SLA_RECORDS: SlaRecord[] = build()

/**
 * Odoo stage → portal event (backend setting `hr_stage_map`): renaming a stage in Odoo does not break a rule, HR re-points it here.
 * `ignore` = the stage does not move any clock.
 */
export interface StageMapRow {
  odooStage: string
  model: 'hr.applicant' | 'approval.request'
  event: string
}
export const DEFAULT_STAGE_MAP: StageMapRow[] = [
  { odooStage: 'New', model: 'hr.applicant', event: 'applied' },
  { odooStage: 'Initial Qualification', model: 'hr.applicant', event: 'screening' },
  { odooStage: 'First Interview', model: 'hr.applicant', event: 'interview' },
  { odooStage: 'Second Interview', model: 'hr.applicant', event: 'ignore' },
  { odooStage: 'Contract Proposal', model: 'hr.applicant', event: 'offer' },
  { odooStage: 'Contract Signed', model: 'hr.applicant', event: 'hired' },
  { odooStage: 'Refused', model: 'hr.applicant', event: 'cancelled' },
  { odooStage: 'To Submit', model: 'approval.request', event: 'ignore' },
  { odooStage: 'Submitted', model: 'approval.request', event: 'submitted' },
  { odooStage: 'Approved', model: 'approval.request', event: 'approved' },
  { odooStage: 'Done', model: 'approval.request', event: 'closed' },
  { odooStage: 'Cancelled', model: 'approval.request', event: 'cancelled' },
]
const MAP_KEY = 'psicx.hrStageMap'
function readMap(): StageMapRow[] {
  try {
    const raw = sharedStorage.getItem(MAP_KEY)
    if (raw) return JSON.parse(raw) as StageMapRow[]
  } catch {
    /* storage unavailable */
  }
  return DEFAULT_STAGE_MAP
}
let stageMap = readMap()
const mapListeners = new Set<() => void>()
export function useStageMap(): StageMapRow[] {
  return useSyncExternalStore(
    (l) => {
      mapListeners.add(l)
      return () => mapListeners.delete(l)
    },
    () => stageMap,
    () => stageMap,
  )
}
export function saveStageMap(next: StageMapRow[]) {
  stageMap = next
  try {
    sharedStorage.setItem(MAP_KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  mapListeners.forEach((l) => l())
}
