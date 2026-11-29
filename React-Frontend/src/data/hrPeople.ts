import type { Bi, EnvId } from '../types'
import { seededRandom, intBetween, pick } from '../utils/random'
import { AGENTS, agentHistory, agentMetrics } from './agents'

/**
 * Employees and their performance (29 Nov, owner), as the portal will read them from Odoo (see the doc "CX Portal: Odoo HR
 * integration, technical request"): every employee with environment, department, division, job and manager; a customer-facing tag;
 * KPIs per job position (quantitative or soft skill, weight, objective, target, cycle, source); a score per employee and period; and
 * soft-skill (competency) levels. Every record carries its environment so each view filters by Dubai, Abu Dhabi, PSI Assets and
 * PSI-AI. Field names follow the Odoo models (hr.employee, hr.department, hr.job, KPI and score models, hr.employee.skill).
 *
 * Prototype: generated sample data, the same on every load; names, emails and phones are invented. The page is the HR director's,
 * the Super admin's and the Admin's only (29 Nov, owner), so employees are shown with their name.
 */
export interface HrDepartment {
  id: string
  name: Bi
  /** Top-level parent: the division. */
  division: Bi
  customerFacing: boolean
}

export const DEPARTMENTS: HrDepartment[] = [
  { id: 'd-sales', name: { en: 'Sales', ar: 'المبيعات' }, division: { en: 'Commercial', ar: 'التجاري' }, customerFacing: true },
  { id: 'd-leasing', name: { en: 'Leasing', ar: 'التأجير' }, division: { en: 'Commercial', ar: 'التجاري' }, customerFacing: true },
  { id: 'd-as', name: { en: 'After-Sales', ar: 'ما بعد البيع' }, division: { en: 'Customer service', ar: 'خدمة العملاء' }, customerFacing: true },
  { id: 'd-ss', name: { en: 'Sales support', ar: 'دعم المبيعات' }, division: { en: 'Operations', ar: 'العمليات' }, customerFacing: false },
  {
    id: 'd-hr',
    name: { en: 'HR operations', ar: 'عمليات الموارد البشرية' },
    division: { en: 'Support functions', ar: 'الوظائف المساندة' },
    customerFacing: false,
  },
  { id: 'd-pur', name: { en: 'Purchasing', ar: 'المشتريات' }, division: { en: 'Support functions', ar: 'الوظائف المساندة' }, customerFacing: false },
  { id: 'd-fin', name: { en: 'Finance', ar: 'المالية' }, division: { en: 'Support functions', ar: 'الوظائف المساندة' }, customerFacing: false },
]

export interface HrJob {
  id: string
  name: Bi
  departmentId: string
}
export const JOBS: HrJob[] = [
  { id: 'j-agent', name: { en: 'Sales agent', ar: 'وكيل مبيعات' }, departmentId: 'd-sales' },
  { id: 'j-lease', name: { en: 'Leasing agent', ar: 'وكيل تأجير' }, departmentId: 'd-leasing' },
  { id: 'j-as', name: { en: 'After-Sales officer', ar: 'موظف ما بعد البيع' }, departmentId: 'd-as' },
  { id: 'j-ss', name: { en: 'Sales support officer', ar: 'موظف دعم مبيعات' }, departmentId: 'd-ss' },
  { id: 'j-rec', name: { en: 'Recruiter', ar: 'موظف توظيف' }, departmentId: 'd-hr' },
  { id: 'j-pur', name: { en: 'Purchasing officer', ar: 'موظف مشتريات' }, departmentId: 'd-pur' },
  { id: 'j-acc', name: { en: 'Accountant', ar: 'محاسب' }, departmentId: 'd-fin' },
]

export interface HrEmployee {
  /** Odoo hr.employee id, shown as a reference. */
  ref: string
  envId: EnvId
  departmentId: string
  jobId: string
  managerRef?: string
  customerFacing: boolean
  joinedOn: string
  active: boolean
  /** The employee's user id in the CRM (identity mapping Odoo ↔ CRM). Set for the people the CRM measures (sales agents). */
  crmUserId?: string
  /** Odoo: name, work_email, mobile_phone (sample, invented). */
  name: Bi
  email: string
  phone: string
  /** Odoo: job grade (custom field or contract's structure). */
  grade: string
  contractType: 'full_time' | 'part_time' | 'probation'
  /** Office / branch (work_location_id). */
  location: Bi
  languages: string[]
  /** Training courses completed (from L&D or Odoo eLearning). */
  trainings: { name: Bi; on: string }[]
  /** Recognitions or awards recorded by HR. */
  recognitions: { name: Bi; on: string }[]
}

const FIRST: [string, string][] = [
  ['Ahmad', 'أحمد'],
  ['Omar', 'عمر'],
  ['Khaled', 'خالد'],
  ['Yousef', 'يوسف'],
  ['Rami', 'رامي'],
  ['Faisal', 'فيصل'],
  ['Tariq', 'طارق'],
  ['Hassan', 'حسن'],
  ['Ali', 'علي'],
  ['Sami', 'سامي'],
  ['Ziad', 'زياد'],
  ['Nour', 'نور'],
  ['Lina', 'لينا'],
  ['Sara', 'سارة'],
  ['Rania', 'رانيا'],
  ['Dana', 'دانا'],
  ['Hala', 'هالة'],
  ['Mariam', 'مريم'],
  ['Reem', 'ريم'],
  ['Aya', 'آية'],
  ['Priya', 'بريا'],
  ['Rahul', 'راهول'],
  ['Anna', 'آنا'],
  ['James', 'جيمس'],
  ['Maria', 'ماريا'],
  ['Arjun', 'أرجون'],
]
const LAST: [string, string][] = [
  ['Haddad', 'حداد'],
  ['Khoury', 'خوري'],
  ['Saleh', 'صالح'],
  ['Nasser', 'ناصر'],
  ['Mansour', 'منصور'],
  ['Hamdan', 'حمدان'],
  ['Qasem', 'قاسم'],
  ['Barakat', 'بركات'],
  ['Darwish', 'درويش'],
  ['Shami', 'شامي'],
  ['Rahman', 'رحمن'],
  ['Fares', 'فارس'],
  ['Menon', 'مينون'],
  ['Fernandes', 'فرنانديز'],
  ['Smith', 'سميث'],
  ['Petrova', 'بتروفا'],
]
const LOCATIONS: Record<EnvId, Bi[]> = {
  dub: [
    { en: 'Dubai, Business Bay office', ar: 'دبي، مكتب الخليج التجاري' },
    { en: 'Dubai, Dubai Hills sales centre', ar: 'دبي، مركز مبيعات دبي هيلز' },
  ],
  auh: [
    { en: 'Abu Dhabi, Al Reem office', ar: 'أبوظبي، مكتب جزيرة الريم' },
    { en: 'Abu Dhabi, Yas sales centre', ar: 'أبوظبي، مركز مبيعات ياس' },
  ],
  ast: [{ en: 'Abu Dhabi, PSI Assets office', ar: 'أبوظبي، مكتب PSI Assets' }],
  ai: [{ en: 'Remote (PSI-AI)', ar: 'عن بُعد (PSI-AI)' }],
}
const COURSES: Bi[] = [
  { en: 'Customer experience basics', ar: 'أساسيات تجربة العملاء' },
  { en: 'Handling complaints', ar: 'التعامل مع الشكاوى' },
  { en: 'CRM and My Leads', ar: 'CRM وMy Leads' },
  { en: 'Product training: new launches', ar: 'التدريب على المنتجات: المشاريع الجديدة' },
  { en: 'Negotiation skills', ar: 'مهارات التفاوض' },
  { en: 'Code of conduct', ar: 'مدونة السلوك' },
]
const AWARDS: Bi[] = [
  { en: 'Employee of the month', ar: 'موظف الشهر' },
  { en: 'Top closer of the quarter', ar: 'الأعلى إغلاقاً للصفقات في الربع' },
  { en: 'Customer compliment', ar: 'إشادة من عميل' },
]

/** Personal and job details on a separate random stream, so the KPI sample stays the same. */
function addDetails(employees: HrEmployee[]) {
  const rng = seededRandom(29_4471)
  const used = new Set<string>()
  const firstOf = new Map<string, string>()
  for (const e of employees) {
    let f: [string, string], l: [string, string], key: string
    do {
      f = pick(rng, FIRST)
      l = pick(rng, LAST)
      key = f[0] + l[0]
    } while (used.has(key) && used.size < FIRST.length * LAST.length)
    used.add(key)
    if (!e.crmUserId) {
      e.name = { en: `${f[0]} ${l[0]}`, ar: `${f[1]} ${l[1]}` }
      e.email = `${f[0]}.${l[0]}`.toLowerCase() + '@psinv.sample'
    }
    // 29 Nov: employee surveys need a name and a work email for everyone; an employee linked to the CRM keeps the CRM name
    if (!e.name?.en) e.name = { en: `${f[0]} ${l[0]}`, ar: `${f[1]} ${l[1]}` }
    if (!e.email) e.email = `${e.name.en.replace(/\s+/g, '.')}`.toLowerCase() + '@psinv.sample'
    e.phone = `+971 5${intBetween(rng, 0, 8)} ${intBetween(rng, 100, 999)} ${intBetween(rng, 1000, 9999)}`
    const team = `${e.envId}|${e.departmentId}`
    if (firstOf.has(team)) e.managerRef = firstOf.get(team)
    else firstOf.set(team, e.ref)
    e.grade = firstOf.get(team) === e.ref ? `G${intBetween(rng, 7, 9)}` : `G${intBetween(rng, 3, 6)}`
    e.contractType = e.joinedOn >= '2026-08' ? 'probation' : rng() < 0.06 ? 'part_time' : 'full_time'
    e.location = pick(rng, LOCATIONS[e.envId])
    e.languages = rng() < 0.6 ? ['English', 'Arabic'] : rng() < 0.5 ? ['English', 'Hindi'] : ['English', 'Russian']
    e.trainings = COURSES.filter(() => rng() < 0.45).map((c) => ({
      name: c,
      on: `2026-${String(intBetween(rng, 1, 11)).padStart(2, '0')}-${String(intBetween(rng, 1, 28)).padStart(2, '0')}`,
    }))
    e.recognitions = rng() < 0.22 ? [{ name: pick(rng, AWARDS), on: `2026-${String(intBetween(rng, 1, 11)).padStart(2, '0')}-01` }] : []
  }
}

export type KpiType = 'quantitative' | 'soft_skill'
/**
 * Where a KPI's actual is read from (29 Nov, owner): always the system that records the work, never a file. Sales and leasing
 * (leads, activities, conversion, customer score, leases, maintenance) from the CRM, the same records the Sales agents report reads;
 * HR, purchasing and appraisals from Odoo; `not_recorded` = no system records it yet (a gap to close, never a number to type in).
 */
export type KpiSource = 'odoo' | 'crm' | 'not_recorded'
export type KpiCycle = 'monthly' | 'quarterly' | 'half_year' | 'yearly'

export const KPI_SOURCE_LABEL: Record<KpiSource, Bi> = {
  odoo: { en: 'Odoo', ar: 'Odoo' },
  crm: { en: 'CRM', ar: 'CRM' },
  not_recorded: { en: 'Not recorded', ar: 'غير مسجّل' },
}
export const KPI_CYCLE_LABEL: Record<KpiCycle, Bi> = {
  monthly: { en: 'Monthly', ar: 'شهري' },
  quarterly: { en: 'Quarterly', ar: 'ربع سنوي' },
  half_year: { en: 'Every 6 months', ar: 'كل 6 أشهر' },
  yearly: { en: 'Yearly', ar: 'سنوي' },
}

export interface HrKpi {
  id: string
  jobId: string
  name: Bi
  type: KpiType
  /** Share of the position's score, %. The KPIs of one position add up to 100. */
  weight: number
  objective: Bi
  target: number
  unit: string
  higherIsBetter: boolean
  cycle: KpiCycle
  source: KpiSource
}

const k = (
  id: string,
  jobId: string,
  en: string,
  ar: string,
  type: KpiType,
  weight: number,
  obj: Bi,
  target: number,
  unit: string,
  cycle: KpiCycle,
  source: KpiSource,
  higherIsBetter = true,
): HrKpi => ({
  id,
  jobId,
  name: { en, ar },
  type,
  weight,
  objective: obj,
  target,
  unit,
  higherIsBetter,
  cycle,
  source,
})
const O_REV: Bi = { en: 'Grow revenue', ar: 'نمو الإيرادات' }
const O_CX: Bi = { en: 'Customer experience', ar: 'تجربة العملاء' }
const O_EFF: Bi = { en: 'Efficiency', ar: 'الكفاءة' }
const O_PEOPLE: Bi = { en: 'People and conduct', ar: 'الأفراد والسلوك' }

export const KPIS: HrKpi[] = [
  // Sales agent: the same four measures as the Sales agents report (CRM lead and activity SLAs, conversion, customer score)
  k('k1', 'j-agent', 'First response within SLA', 'الرد الأول ضمن المهلة', 'quantitative', 30, O_CX, 90, '%', 'monthly', 'crm'),
  k('k2', 'j-agent', 'Lead activities on time', 'أنشطة العملاء المحتملين في موعدها', 'quantitative', 25, O_CX, 85, '%', 'monthly', 'crm'),
  k('k3', 'j-agent', 'Lead conversion', 'تحويل العملاء المحتملين', 'quantitative', 25, O_REV, 20, '%', 'monthly', 'crm'),
  k('k4', 'j-agent', 'Customer score', 'تقييم العملاء', 'quantitative', 20, O_CX, 4.2, '/5', 'monthly', 'crm'),
  k('k5', 'j-lease', 'Leases signed', 'عقود الإيجار الموقعة', 'quantitative', 40, O_REV, 8, 'leases', 'monthly', 'crm'),
  k('k6', 'j-lease', 'Renewal rate', 'نسبة التجديد', 'quantitative', 30, O_REV, 75, '%', 'quarterly', 'crm'),
  k('k7', 'j-lease', 'Attitude', 'السلوك', 'soft_skill', 30, O_PEOPLE, 4, '/5', 'half_year', 'odoo'),
  k('k11', 'j-as', 'Maintenance closed on time', 'الصيانة المغلقة في موعدها', 'quantitative', 50, O_CX, 90, '%', 'monthly', 'crm'),
  k('k12', 'j-as', 'Customer handling', 'التعامل مع العملاء', 'soft_skill', 50, O_CX, 4, '/5', 'quarterly', 'odoo'),
  k('k13', 'j-ss', 'Requests answered same day', 'الطلبات المجابة في نفس اليوم', 'quantitative', 60, O_EFF, 95, '%', 'monthly', 'crm'),
  k('k14', 'j-ss', 'Communication skills', 'مهارات التواصل', 'soft_skill', 40, O_PEOPLE, 4, '/5', 'half_year', 'odoo'),
  k('k15', 'j-rec', 'Time to hire', 'وقت التوظيف', 'quantitative', 50, O_EFF, 30, 'days', 'monthly', 'odoo', false),
  k('k16', 'j-rec', 'Hires against target', 'التعيينات مقابل الهدف', 'quantitative', 50, O_PEOPLE, 100, '%', 'monthly', 'odoo'),
  k('k17', 'j-pur', 'Discount negotiated', 'الخصم المتفاوض عليه', 'quantitative', 50, O_EFF, 8, '%', 'quarterly', 'odoo'),
  k('k18', 'j-pur', 'Delivery on time', 'التسليم في الموعد', 'quantitative', 50, O_EFF, 95, '%', 'monthly', 'odoo'),
  k('k19', 'j-acc', 'Month-end close on time', 'الإقفال الشهري في موعده', 'quantitative', 100, O_EFF, 100, '%', 'monthly', 'not_recorded'),
]

/** One employee's result for one KPI in one period. `envId` is the employee's environment in that period. */
export interface KpiScore {
  employeeRef: string
  kpiId: string
  envId: EnvId
  period: string
  actual: number
  /** 0..100: the actual against the target (capped at 120 for over-achievement shown as 100+). */
  score: number
}

const ENVS: EnvId[] = ['dub', 'auh', 'ast', 'ai']
export const PERIODS = ['2026-09', '2026-10', '2026-11'] as const

const SCORE_NOW = Date.parse('2026-11-29T06:40:00Z')

/** A sales agent's monthly KPI results, computed from the CRM records the Sales agents report uses (data/agents.ts). */
function crmScores(e: HrEmployee): KpiScore[] {
  const ag = AGENTS.find((a) => a.id === e.crmUserId)
  if (!ag) return []
  const history = agentHistory(ag, SCORE_NOW)
  const out: KpiScore[] = []
  for (const period of PERIODS) {
    const m = agentMetrics(history.filter((r) => r.at.startsWith(period)))
    const actuals: Record<string, number | null> = { k1: m.firstOnTimePct, k2: m.actsOnTimePct, k3: m.conversionPct, k4: m.avgScore }
    for (const kpi of KPIS.filter((k) => k.jobId === 'j-agent')) {
      const a = actuals[kpi.id]
      if (a === null || a === undefined) continue
      const actual = Math.round(a * 10) / 10
      out.push({ employeeRef: e.ref, kpiId: kpi.id, envId: e.envId, period, actual, score: Math.min(120, Math.round((actual / kpi.target) * 100)) })
    }
  }
  return out
}

function build() {
  const rng = seededRandom(29_1126)
  const employees: HrEmployee[] = []
  let n = 0
  for (const env of ENVS) {
    for (const j of JOBS) {
      // PSI Assets has leasing, not sales; PSI-AI is small
      // sales agents are the CRM's agents (added below), so their numbers are the Sales agents report's numbers
      if (j.id === 'j-agent') continue
      if (env !== 'ast' && j.id === 'j-lease' && env !== 'dub') continue
      const count = env === 'ai' ? intBetween(rng, 1, 3) : intBetween(rng, 2, 5)
      const dep = DEPARTMENTS.find((d) => d.id === j.departmentId)!
      for (let i = 0; i < count; i++) {
        n++
        employees.push({
          ref: `E-${String(1000 + n)}`,
          envId: env,
          departmentId: j.departmentId,
          jobId: j.id,
          customerFacing: dep.customerFacing,
          joinedOn: `20${intBetween(rng, 19, 26)}-${String(intBetween(rng, 1, 12)).padStart(2, '0')}-01`,
          active: rng() > 0.05,
          // everyone measured by the CRM carries their CRM user id (sample); the sales agents use the real agent ids below
          crmUserId: KPIS.some((k) => k.jobId === j.id && k.source === 'crm') ? `crm-u-${1000 + n}` : undefined,
        } as HrEmployee)
      }
    }
  }
  // Sales agents: one employee per CRM sales agent, linked by the CRM user id. The CRM keeps the name in English; the Arabic is written
  // here so the HR pages read in Arabic (bilingual is a hard requirement; found 29 Nov by the i18n test).
  const AR_NAME: Record<string, string> = {
    'ag-layla': 'ليلى حداد',
    'ag-omar': 'عمر صالح',
    'ag-rania': 'رانيا خوري',
    'ag-tariq': 'طارق منصور',
    'ag-hadi': 'هادي ناصر',
    'ag-reem': 'ريم عودة',
    'ag-sara': 'سارة إدريس',
    'ag-yousef': 'يوسف كرم',
    'ag-ahmad': 'أحمد زعبي',
    'ag-salma': 'سلمى نصر',
    'ag-wael': 'وائل غانم',
    'ag-lara': 'لارا حداد',
    'ag-nizar': 'نزار طه',
  }
  for (const ag of AGENTS.filter((x) => x.kind === 'sales' && x.crm && x.envId)) {
    n++
    const [first, ...rest] = ag.name.split(' ')
    employees.push({
      ref: `E-${String(1000 + n)}`,
      envId: ag.envId!,
      departmentId: 'd-sales',
      jobId: 'j-agent',
      customerFacing: true,
      joinedOn: `20${intBetween(rng, 19, 25)}-${String(intBetween(rng, 1, 12)).padStart(2, '0')}-01`,
      active: true,
      crmUserId: ag.id,
      name: { en: ag.name, ar: AR_NAME[ag.id] ?? ag.name },
      email: `${first}.${rest.join('')}`.toLowerCase() + '@psinv.sample',
    } as HrEmployee)
  }
  const scores: KpiScore[] = []
  for (const e of employees) {
    if (!e.active) continue
    if (e.jobId === 'j-agent') {
      scores.push(...crmScores(e))
      continue
    }
    // each employee has a level and, for a few, a drift over the months, so the trend means something
    const base = 0.62 + rng() * 0.5
    const drift = rng() < 0.15 ? (rng() < 0.5 ? -0.06 : 0.06) : 0
    for (const kpi of KPIS.filter((x) => x.jobId === e.jobId && x.source !== 'not_recorded')) {
      for (const period of PERIODS) {
        if (kpi.cycle !== 'monthly' && period !== '2026-09') continue
        const ratio = Math.max(0.3, base + drift * PERIODS.indexOf(period) + (rng() - 0.5) * 0.08)
        const actual = kpi.higherIsBetter ? Math.round(kpi.target * ratio * 10) / 10 : Math.round((kpi.target / ratio) * 10) / 10
        scores.push({ employeeRef: e.ref, kpiId: kpi.id, envId: e.envId, period, actual, score: Math.min(120, Math.round(ratio * 100)) })
      }
    }
  }
  return { employees, scores, pick }
}

const SAMPLE = build()
addDetails(SAMPLE.employees)
export const EMPLOYEES: HrEmployee[] = SAMPLE.employees
export const KPI_SCORES: KpiScore[] = SAMPLE.scores
export const departmentOf = (id: string) => DEPARTMENTS.find((d) => d.id === id)!
export const jobOf = (id: string) => JOBS.find((j) => j.id === id)!

export const CONTRACT_LABEL: Record<HrEmployee['contractType'], Bi> = {
  full_time: { en: 'Full time', ar: 'دوام كامل' },
  part_time: { en: 'Part time', ar: 'دوام جزئي' },
  probation: { en: 'On probation', ar: 'فترة تجربة' },
}
export const employeeOf = (ref?: string) => (ref ? EMPLOYEES.find((e) => e.ref === ref) : undefined)
