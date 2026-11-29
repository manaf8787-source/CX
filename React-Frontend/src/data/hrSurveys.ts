import { useSyncExternalStore } from 'react'
import type { Bi, EnvId } from '../types'
import { isVisible, type Answers } from '../utils/msDynamic'
import type { MsQuestion } from './msBuilder'
import { EMPLOYEES, type HrEmployee } from './hrPeople'
import { seededRandom, intBetween } from '../utils/random'

/**
 * Internal employee surveys (29 Nov, owner): the HR director builds a survey in the portal (dynamic: answer types, conditions,
 * required questions), picks who gets it (environment, department, job, customer-facing) and how it goes out (Odoo Links, work
 * email, WhatsApp, SMS, or a QR code), and launches it. Every employee answers **once**: the employee must be registered (Odoo
 * Links login or the work-email link tied to their employee id), and a second answer is refused. HR director creates and launches;
 * the Super admin and the Admin can view. Questions reuse the mystery-shopper question model (types and show-if conditions), without
 * scoring. Backend: HR-Employee-Surveys-Backend-Spec (in Survey-Contact-Policy-Backend-Spec.md, part B).
 *
 * Prototype: surveys and answers in this browser's localStorage; sample answers for the seeded surveys.
 */
export type SurveyStatus = 'draft' | 'scheduled' | 'live' | 'closed'
export const SURVEY_STATUS_LABEL: Record<SurveyStatus, Bi> = {
  draft: { en: 'Draft', ar: 'مسودة' },
  scheduled: { en: 'Scheduled', ar: 'مجدول' },
  live: { en: 'Live', ar: 'قيد التشغيل' },
  closed: { en: 'Closed', ar: 'مغلق' },
}

export type HrChannel = 'odoo_links' | 'email' | 'whatsapp' | 'sms' | 'qr'
export const HR_CHANNEL_LABEL: Record<HrChannel, Bi> = {
  odoo_links: { en: 'Odoo Links (app and module)', ar: 'Odoo Links (التطبيق والموديول)' },
  email: { en: 'Work email link', ar: 'رابط على البريد الوظيفي' },
  whatsapp: { en: 'WhatsApp link', ar: 'رابط واتساب' },
  sms: { en: 'SMS link', ar: 'رابط SMS' },
  qr: { en: 'QR code (staff without email)', ar: 'رمز QR (للموظفين بلا بريد)' },
}

export interface Audience {
  /** Empty = all. */
  envs: EnvId[]
  departments: string[]
  jobs: string[]
  customerFacing: 'all' | 'yes' | 'no'
  /** Leave out people who joined less than this many days ago (0 = everyone). */
  minTenureDays: number
}

export interface HrSurvey {
  id: string
  title: Bi
  intro: Bi
  status: SurveyStatus
  /** Answers are tied to the employee for the one-answer rule, but HR sees results only in groups of at least `minGroup`. */
  anonymous: boolean
  minGroup: number
  questions: MsQuestion[]
  audience: Audience
  channels: HrChannel[]
  opensOn: string
  closesOn: string
  /** Reminders to those who have not answered, this many days before closing. */
  remindDaysBefore: number[]
  createdBy: string
  createdAt: string
  launchedAt?: string
}

export interface HrSurveyResponse {
  surveyId: string
  employeeRef: string
  submittedAt: string
  channel: HrChannel
  answers: Answers
}

export function audienceOf(a: Audience, employees: HrEmployee[] = EMPLOYEES, now = Date.parse('2026-11-29T06:40:00Z')): HrEmployee[] {
  return employees.filter(
    (e) =>
      e.active &&
      (a.envs.length === 0 || a.envs.includes(e.envId)) &&
      (a.departments.length === 0 || a.departments.includes(e.departmentId)) &&
      (a.jobs.length === 0 || a.jobs.includes(e.jobId)) &&
      (a.customerFacing === 'all' || e.customerFacing === (a.customerFacing === 'yes')) &&
      (a.minTenureDays === 0 || now - Date.parse(e.joinedOn) >= a.minTenureDays * 86_400_000),
  )
}

/** Problems that stop a survey from being launched. */
export function validateSurvey(s: HrSurvey): string[] {
  const out: string[] = []
  if (!s.title.en.trim()) out.push('title')
  if (s.questions.length === 0) out.push('questions')
  if (s.questions.some((q) => !q.text.en.trim())) out.push('question_text')
  if (s.questions.some((q) => ['single', 'multi', 'dropdown'].includes(q.type) && (q.options ?? []).length < 2)) out.push('options')
  s.questions.forEach((q, i) => {
    if (q.showIf && s.questions.findIndex((x) => x.id === q.showIf!.questionId) >= i) out.push('condition')
  })
  if (s.channels.length === 0) out.push('channels')
  if (!(s.opensOn && s.closesOn && s.opensOn <= s.closesOn)) out.push('dates')
  if (audienceOf(s.audience).length === 0) out.push('audience')
  if (s.anonymous && s.minGroup < 3) out.push('minGroup')
  return [...new Set(out)]
}

/** The one-answer rule: true when this employee may still answer. */
export function canAnswer(surveyId: string, employeeRef: string, responses: HrSurveyResponse[]): boolean {
  return !responses.some((r) => r.surveyId === surveyId && r.employeeRef === employeeRef)
}

const q = (id: string, en: string, ar: string, type: MsQuestion['type'], extra: Partial<MsQuestion> = {}): MsQuestion => ({
  id,
  text: { en, ar },
  type,
  weight: 0,
  critical: false,
  required: true,
  ...extra,
})
const opt = (id: string, en: string, ar: string) => ({ id, label: { en, ar }, score: 0 })

const ALL: Audience = { envs: [], departments: [], jobs: [], customerFacing: 'all', minTenureDays: 0 }

export const SEED_SURVEYS: HrSurvey[] = [
  {
    id: 'hs-pulse-q4',
    title: { en: 'Employee pulse, Q4 2026', ar: 'نبض الموظفين، الربع الرابع 2026' },
    intro: { en: 'Five minutes. Your answers are seen only in groups of 5 or more.', ar: 'خمس دقائق. إجاباتك تُرى فقط ضمن مجموعات من 5 أشخاص أو أكثر.' },
    status: 'closed',
    anonymous: true,
    minGroup: 5,
    questions: [
      q('p1', 'How likely are you to recommend PSI as a place to work?', 'ما مدى احتمال أن توصي بـ PSI كمكان للعمل؟', 'rating'),
      q('p2', 'Do you have the tools you need to do your job well?', 'هل لديك الأدوات التي تحتاجها لأداء عملك جيداً؟', 'yesno'),
      q('p3', 'Which tools are missing?', 'ما الأدوات الناقصة؟', 'multi', {
        showIf: { questionId: 'p2', optionIds: ['no'] },
        options: [
          opt('crm', 'CRM access or training', 'صلاحية أو تدريب على CRM'),
          opt('leads', 'Leads', 'العملاء المحتملون'),
          opt('laptop', 'Laptop or phone', 'حاسوب أو هاتف'),
          opt('other', 'Something else', 'شيء آخر'),
        ],
      }),
      q('p4', 'How clear are your targets and KPIs?', 'ما مدى وضوح أهدافك ومؤشرات أدائك؟', 'rating'),
      q('p5', 'What one thing should PSI change?', 'ما الشيء الواحد الذي يجب أن تغيّره PSI؟', 'text', { required: false }),
    ],
    audience: ALL,
    channels: ['odoo_links', 'email'],
    opensOn: '2026-11-01',
    closesOn: '2026-11-20',
    remindDaysBefore: [7, 2],
    createdBy: 'HR director',
    createdAt: '2026-10-28',
    launchedAt: '2026-11-01',
  },
  {
    id: 'hs-onboarding',
    title: { en: 'Your first 90 days', ar: 'أول 90 يوماً لك' },
    intro: {
      en: 'For people who joined this year. Not anonymous: HR may follow up with you.',
      ar: 'لمن انضم هذا العام. ليس مجهول الهوية: قد تتواصل معك الموارد البشرية.',
    },
    status: 'live',
    anonymous: false,
    minGroup: 5,
    questions: [
      q(
        'o1',
        'Were your system accounts (CRM, My Leads, Avaya) ready on your first day?',
        'هل كانت حساباتك على الأنظمة (CRM، My Leads، Avaya) جاهزة في يومك الأول؟',
        'yesno',
      ),
      q('o2', 'How many days did you wait?', 'كم يوماً انتظرت؟', 'dropdown', {
        showIf: { questionId: 'o1', optionIds: ['no'] },
        options: [opt('d1', '1–2 days', '1–2 يوم'), opt('d3', '3–5 days', '3–5 أيام'), opt('d6', 'More than 5 days', 'أكثر من 5 أيام')],
      }),
      q('o3', 'How useful was the product training?', 'ما مدى فائدة التدريب على المنتجات؟', 'rating'),
      q('o4', 'Who helped you most in your first weeks?', 'من ساعدك أكثر في أسابيعك الأولى؟', 'single', {
        options: [
          opt('mgr', 'My manager', 'مديري'),
          opt('buddy', 'A colleague / buddy', 'زميل / مرافق'),
          opt('hr', 'HR', 'الموارد البشرية'),
          opt('none', 'Nobody', 'لا أحد'),
        ],
      }),
      q('o5', 'Anything we should fix for the next joiners?', 'هل هناك ما يجب إصلاحه للموظفين الجدد القادمين؟', 'text', { required: false }),
    ],
    audience: { ...ALL, minTenureDays: 0 },
    channels: ['odoo_links', 'whatsapp'],
    opensOn: '2026-11-24',
    closesOn: '2026-12-08',
    remindDaysBefore: [5, 1],
    createdBy: 'HR director',
    createdAt: '2026-11-22',
    launchedAt: '2026-11-24',
  },
  {
    id: 'hs-draft-cf',
    title: { en: 'Customer-facing staff: what slows you down', ar: 'موظفو التعامل مع العملاء: ما الذي يبطئك' },
    intro: { en: 'Draft.', ar: 'مسودة.' },
    status: 'draft',
    anonymous: true,
    minGroup: 5,
    questions: [q('c1', 'What slows you down most when serving a customer?', 'ما الذي يبطئك أكثر عند خدمة العميل؟', 'text')],
    audience: { ...ALL, customerFacing: 'yes' },
    channels: ['odoo_links'],
    opensOn: '2026-12-07',
    closesOn: '2026-12-21',
    remindDaysBefore: [3],
    createdBy: 'HR director',
    createdAt: '2026-11-29',
  },
]

function sampleResponses(): HrSurveyResponse[] {
  const rng = seededRandom(29_7788)
  const out: HrSurveyResponse[] = []
  for (const s of SEED_SURVEYS.filter((x) => x.status !== 'draft')) {
    const people = audienceOf(s.audience)
    const rate = s.status === 'closed' ? 0.74 : 0.41
    for (const e of people) {
      if (rng() > rate) continue
      const a: Answers = {}
      for (const qq of s.questions) {
        if (!isVisible(qq, s.questions, a)) continue
        if (qq.type === 'rating') a[qq.id] = intBetween(rng, 2, 5)
        else if (qq.type === 'yesno') a[qq.id] = rng() < 0.7 ? 'yes' : 'no'
        else if (qq.type === 'single' || qq.type === 'dropdown') a[qq.id] = qq.options![intBetween(rng, 0, qq.options!.length - 1)].id
        else if (qq.type === 'multi') a[qq.id] = qq.options!.filter(() => rng() < 0.4).map((o) => o.id)
      }
      const ch = s.channels[intBetween(rng, 0, s.channels.length - 1)]
      out.push({
        surveyId: s.id,
        employeeRef: e.ref,
        submittedAt:
          s.status === 'closed' ? `2026-11-${String(intBetween(rng, 2, 19)).padStart(2, '0')}` : `2026-11-${String(intBetween(rng, 24, 28)).padStart(2, '0')}`,
        channel: ch,
        answers: a,
      })
    }
  }
  return out
}

const KEY = 'psicx.hrSurveys'
interface Store {
  surveys: HrSurvey[]
  responses: HrSurveyResponse[]
}
function read(): Store {
  try {
    const raw = localStorage.getItem(KEY)
    if (raw) return JSON.parse(raw) as Store
  } catch {
    /* storage unavailable */
  }
  return { surveys: SEED_SURVEYS, responses: sampleResponses() }
}
let store = read()
const listeners = new Set<() => void>()
function write(next: Store) {
  store = next
  try {
    localStorage.setItem(KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}
export function useHrSurveys(): Store {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l)
      return () => listeners.delete(l)
    },
    () => store,
    () => store,
  )
}
export function saveHrSurvey(s: HrSurvey) {
  const exists = store.surveys.some((x) => x.id === s.id)
  write({ ...store, surveys: exists ? store.surveys.map((x) => (x.id === s.id ? s : x)) : [s, ...store.surveys] })
}
/** Records an answer; refused (false) when this employee already answered this survey. */
export function submitHrSurvey(r: HrSurveyResponse): boolean {
  if (!canAnswer(r.surveyId, r.employeeRef, store.responses)) return false
  write({ ...store, responses: [...store.responses, r] })
  return true
}
