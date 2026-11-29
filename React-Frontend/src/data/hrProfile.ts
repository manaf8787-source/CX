import type { Bi, EnvId } from '../types'
import { seededRandom, intBetween, pick } from '../utils/random'
import { EMPLOYEES, JOBS } from './hrPeople'

/**
 * The rest of the Odoo HR picture (29 Nov, owner): skill levels per employee (hr.employee.skill), appraisal cycles (hr.appraisal),
 * environment history (the employee's environment by period), onboarding and exit cases with their steps (activity plans), and the
 * sync status of every Odoo model plus the Excel uploads for KPIs Odoo does not hold. HR director, Super admin and Admin only.
 *
 * Prototype: generated sample data, the same on every load.
 */
const ENVS: EnvId[] = ['dub', 'auh', 'ast', 'ai']
export const PROFILE_NOW = Date.parse('2026-11-29T06:40:00Z')
const DAY = 86_400_000

// --- Skills (soft skills and competencies) -------------------------------------------------------------------------------------

export interface HrSkill {
  id: string
  name: Bi
  /** Expected level per job (1..5); a job missing here does not need the skill. */
  target: Record<string, number>
}
export const SKILLS: HrSkill[] = [
  { id: 'sk-comm', name: { en: 'Communication', ar: 'التواصل' }, target: { 'j-agent': 4, 'j-lease': 4, 'j-cc': 4, 'j-as': 4, 'j-ss': 3, 'j-rec': 4 } },
  { id: 'sk-neg', name: { en: 'Negotiation', ar: 'التفاوض' }, target: { 'j-agent': 4, 'j-lease': 3, 'j-pur': 4 } },
  { id: 'sk-prod', name: { en: 'Product knowledge', ar: 'المعرفة بالمنتج' }, target: { 'j-agent': 4, 'j-lease': 4, 'j-cc': 3, 'j-as': 3, 'j-ss': 3 } },
  { id: 'sk-cmp', name: { en: 'Complaint handling', ar: 'التعامل مع الشكاوى' }, target: { 'j-cc': 4, 'j-as': 4, 'j-lease': 3, 'j-agent': 3 } },
  { id: 'sk-crm', name: { en: 'CRM use', ar: 'استخدام CRM' }, target: { 'j-agent': 4, 'j-lease': 3, 'j-cc': 4, 'j-ss': 4 } },
  {
    id: 'sk-team',
    name: { en: 'Teamwork', ar: 'العمل الجماعي' },
    target: { 'j-agent': 3, 'j-lease': 3, 'j-cc': 3, 'j-as': 3, 'j-ss': 3, 'j-rec': 3, 'j-pur': 3, 'j-acc': 3 },
  },
  { id: 'sk-acc', name: { en: 'Accuracy', ar: 'الدقة' }, target: { 'j-acc': 4, 'j-pur': 4, 'j-ss': 4 } },
]
export interface SkillLevel {
  employeeRef: string
  skillId: string
  level: number
  /** When the level was last rated (the appraisal or a skill review). */
  ratedOn: string
}

// --- Appraisals --------------------------------------------------------------------------------------------------------------

export type AppraisalStatus = 'not_started' | 'self_review' | 'manager_review' | 'done'
export const APPRAISAL_STATUS_LABEL: Record<AppraisalStatus, Bi> = {
  not_started: { en: 'Not started', ar: 'لم يبدأ' },
  self_review: { en: 'Self review', ar: 'التقييم الذاتي' },
  manager_review: { en: 'With the manager', ar: 'لدى المدير' },
  done: { en: 'Done', ar: 'مكتمل' },
}
export const RATING_LABEL: Record<number, Bi> = {
  1: { en: 'Below expectations', ar: 'دون التوقعات' },
  2: { en: 'Needs improvement', ar: 'يحتاج إلى تحسين' },
  3: { en: 'Meets expectations', ar: 'يلبي التوقعات' },
  4: { en: 'Exceeds expectations', ar: 'يفوق التوقعات' },
  5: { en: 'Outstanding', ar: 'متميز' },
}
export interface AppraisalCycle {
  id: string
  name: Bi
  start: string
  deadline: string
}
export const CYCLES: AppraisalCycle[] = [
  { id: '2026-H1', name: { en: 'First half 2026', ar: 'النصف الأول 2026' }, start: '2026-06-15', deadline: '2026-07-15' },
  { id: '2026-H2', name: { en: 'Second half 2026', ar: 'النصف الثاني 2026' }, start: '2026-11-15', deadline: '2026-12-15' },
]
export interface Appraisal {
  employeeRef: string
  cycleId: string
  envId: EnvId
  status: AppraisalStatus
  /** 1..5 once done. */
  rating?: number
  managerRef: string
}

// --- Environment history -----------------------------------------------------------------------------------------------------

export interface EnvMove {
  employeeRef: string
  from: EnvId
  to: EnvId
  on: string
}

// --- Onboarding and exit -----------------------------------------------------------------------------------------------------

export type LifecycleKind = 'onboarding' | 'exit'
export type StepOwner = 'hr' | 'it' | 'manager' | 'finance'
export const OWNER_LABEL: Record<StepOwner, Bi> = {
  hr: { en: 'HR', ar: 'الموارد البشرية' },
  it: { en: 'IT', ar: 'تقنية المعلومات' },
  manager: { en: 'Direct manager', ar: 'المدير المباشر' },
  finance: { en: 'Finance', ar: 'المالية' },
}
export const STEPS: Record<LifecycleKind, { id: string; label: Bi; owner: StepOwner; customerImpact?: boolean }[]> = {
  onboarding: [
    { id: 'contract', label: { en: 'Contract signed', ar: 'توقيع العقد' }, owner: 'hr' },
    { id: 'accounts', label: { en: 'CRM, My Leads and Avaya accounts', ar: 'حسابات CRM وMy Leads وAvaya' }, owner: 'it', customerImpact: true },
    { id: 'documents', label: { en: 'Mandatory documents', ar: 'المستندات الإلزامية' }, owner: 'hr' },
    { id: 'induction', label: { en: 'Induction and product training', ar: 'التعريف والتدريب على المنتجات' }, owner: 'manager', customerImpact: true },
    { id: 'probation_plan', label: { en: 'Probation goals set', ar: 'تحديد أهداف فترة التجربة' }, owner: 'manager' },
  ],
  exit: [
    { id: 'resignation', label: { en: 'Resignation accepted', ar: 'قبول الاستقالة' }, owner: 'hr' },
    { id: 'handover', label: { en: 'Customers and leads handed over', ar: 'تسليم العملاء والعملاء المحتملين' }, owner: 'manager', customerImpact: true },
    { id: 'access', label: { en: 'CRM, My Leads and Avaya access removed', ar: 'إلغاء صلاحيات CRM وMy Leads وAvaya' }, owner: 'it', customerImpact: true },
    { id: 'clearance', label: { en: 'Clearance and final settlement', ar: 'المخالصة والتسوية النهائية' }, owner: 'finance' },
    { id: 'exit_interview', label: { en: 'Exit interview', ar: 'مقابلة إنهاء الخدمة' }, owner: 'hr' },
  ],
}
export interface LifecycleCase {
  id: string
  kind: LifecycleKind
  employeeRef: string
  envId: EnvId
  jobId: string
  /** Joining day, or the last working day. */
  keyDate: string
  /** Step id → done date. */
  done: Record<string, string>
}

// --- Odoo sync and Excel uploads ---------------------------------------------------------------------------------------------

export type SyncState = 'ok' | 'late' | 'not_connected'
export interface OdooModelSync {
  model: string
  label: Bi
  records: number
  lastSync?: string
  state: SyncState
}
export interface KpiUpload {
  id: string
  file: string
  period: string
  kpiIds: string[]
  rows: number
  rejected: number
  uploadedOn: string
  by: Bi
}

function build() {
  const rng = seededRandom(29_3311)
  const skills: SkillLevel[] = []
  const appraisals: Appraisal[] = []
  const moves: EnvMove[] = []
  for (const e of EMPLOYEES) {
    if (!e.active) continue
    const bias = rng() * 1.6 - 0.8
    for (const s of SKILLS) {
      const tgt = s.target[e.jobId]
      if (!tgt) continue
      const level = Math.max(1, Math.min(5, Math.round(tgt + bias + (rng() * 2 - 1))))
      skills.push({ employeeRef: e.ref, skillId: s.id, level, ratedOn: rng() < 0.7 ? '2026-07-10' : '2026-03-20' })
    }
    const mgr = `E-${1000 + intBetween(rng, 1, 40)}`
    const r1 = Math.max(1, Math.min(5, Math.round(3 + bias + (rng() * 1.4 - 0.7))))
    appraisals.push({ employeeRef: e.ref, cycleId: '2026-H1', envId: e.envId, status: 'done', rating: r1, managerRef: mgr })
    const st = pick(rng, ['not_started', 'not_started', 'self_review', 'self_review', 'manager_review', 'done'] as AppraisalStatus[])
    appraisals.push({
      employeeRef: e.ref,
      cycleId: '2026-H2',
      envId: e.envId,
      status: st,
      rating: st === 'done' ? Math.max(1, Math.min(5, r1 + intBetween(rng, -1, 1))) : undefined,
      managerRef: mgr,
    })
    if (rng() < 0.08) {
      const from = pick(
        rng,
        ENVS.filter((x) => x !== e.envId),
      )
      moves.push({ employeeRef: e.ref, from, to: e.envId, on: `2026-${String(intBetween(rng, 2, 10)).padStart(2, '0')}-01` })
    }
  }
  const cases: LifecycleCase[] = []
  for (let i = 0; i < 34; i++) {
    const kind: LifecycleKind = i < 20 ? 'onboarding' : 'exit'
    const key = PROFILE_NOW + (kind === 'onboarding' ? -intBetween(rng, -5, 25) : -intBetween(rng, -12, 15)) * DAY
    const done: Record<string, string> = {}
    STEPS[kind].forEach((s, idx) => {
      const due = key + (kind === 'onboarding' ? idx * 2 - 3 : idx === 2 ? 0 : idx - 2) * DAY
      if (due < PROFILE_NOW && rng() < 0.72) done[s.id] = new Date(due + intBetween(rng, 0, 3) * DAY * (rng() < 0.3 ? 1 : 0)).toISOString().slice(0, 10)
    })
    const job = pick(rng, JOBS)
    cases.push({
      id: `${kind === 'onboarding' ? 'ONB' : 'EXT'}-${7000 + i}`,
      kind,
      employeeRef: `E-${2000 + i}`,
      envId: pick(rng, ENVS),
      jobId: job.id,
      keyDate: new Date(key).toISOString().slice(0, 10),
      done,
    })
  }
  return { skills, appraisals, moves, cases }
}
const S = build()
export const SKILL_LEVELS = S.skills
export const APPRAISALS = S.appraisals
export const ENV_MOVES = S.moves
export const LIFECYCLE_CASES = S.cases

export const ODOO_MODELS: OdooModelSync[] = [
  { model: 'hr.employee', label: { en: 'Employees', ar: 'الموظفون' }, records: EMPLOYEES.length, lastSync: '2026-11-29T06:30:00Z', state: 'ok' },
  { model: 'hr.department', label: { en: 'Departments and divisions', ar: 'الأقسام والقطاعات' }, records: 8, lastSync: '2026-11-29T06:30:00Z', state: 'ok' },
  { model: 'hr.job', label: { en: 'Job positions', ar: 'المسميات الوظيفية' }, records: JOBS.length, lastSync: '2026-11-29T06:30:00Z', state: 'ok' },
  { model: 'hr.applicant', label: { en: 'Recruitment', ar: 'التوظيف' }, records: 160, lastSync: '2026-11-29T06:30:00Z', state: 'ok' },
  { model: 'hr.appraisal', label: { en: 'Appraisals', ar: 'التقييمات' }, records: S.appraisals.length, lastSync: '2026-11-28T22:00:00Z', state: 'late' },
  {
    model: 'hr.employee.skill',
    label: { en: 'Skill levels', ar: 'مستويات المهارات' },
    records: S.skills.length,
    lastSync: '2026-11-29T06:30:00Z',
    state: 'ok',
  },
  {
    model: 'KPI definitions and scores',
    label: { en: 'KPIs (custom model, to be confirmed)', ar: 'المؤشرات (موديل مخصص، بانتظار التأكيد)' },
    records: 0,
    state: 'not_connected',
  },
  {
    model: 'mail.activity (plans)',
    label: { en: 'Onboarding and exit plans', ar: 'خطط التهيئة وإنهاء الخدمة' },
    records: S.cases.length,
    lastSync: '2026-11-29T06:30:00Z',
    state: 'ok',
  },
  {
    model: 'IVR requests (doc 4.1)',
    label: { en: 'Call-center requests to HR', ar: 'طلبات مركز الاتصال للموارد البشرية' },
    records: 0,
    state: 'not_connected',
  },
  {
    model: 'mail.tracking.value',
    label: { en: 'Status-change history', ar: 'سجل تغيّر الحالات' },
    records: 4812,
    lastSync: '2026-11-29T06:30:00Z',
    state: 'ok',
  },
]
export const KPI_UPLOADS: KpiUpload[] = [
  {
    id: 'up-3',
    file: 'cc-qa-scores-2026-11.xlsx',
    period: '2026-11',
    kpiIds: ['k9'],
    rows: 64,
    rejected: 2,
    uploadedOn: '2026-11-27',
    by: { en: 'HR director', ar: 'مدير الموارد البشرية' },
  },
  {
    id: 'up-2',
    file: 'leads-1h-2026-11.xlsx',
    period: '2026-11',
    kpiIds: ['k2'],
    rows: 88,
    rejected: 0,
    uploadedOn: '2026-11-26',
    by: { en: 'HR director', ar: 'مدير الموارد البشرية' },
  },
  {
    id: 'up-1',
    file: 'purchasing-q3.xlsx',
    period: '2026-Q3',
    kpiIds: ['k17', 'k18'],
    rows: 14,
    rejected: 1,
    uploadedOn: '2026-10-05',
    by: { en: 'Admin', ar: 'المسؤول' },
  },
]
