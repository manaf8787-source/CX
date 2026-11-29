import type { Bi, EnvId } from '../types'
import { seededRandom, intBetween, pick } from '../utils/random'

/**
 * Employees and their performance (29 Nov, owner), as the portal will read them from Odoo (see the doc "CX Portal: Odoo HR
 * integration, technical request"): every employee with environment, department, division, job and manager; a customer-facing tag;
 * KPIs per job position (quantitative or soft skill, weight, objective, target, cycle, source); a score per employee and period; and
 * soft-skill (competency) levels. Every record carries its environment so each view filters by Dubai, Abu Dhabi, PSI Assets and
 * PSI-AI. Field names follow the Odoo models (hr.employee, hr.department, hr.job, KPI and score models, hr.employee.skill).
 *
 * Prototype: generated sample data, the same on every load. Employees are shown by reference and job, never by real name.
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
  { id: 'd-cc', name: { en: 'Call center', ar: 'مركز الاتصال' }, division: { en: 'Customer service', ar: 'خدمة العملاء' }, customerFacing: true },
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
  { id: 'j-cc', name: { en: 'Call center agent', ar: 'موظف مركز اتصال' }, departmentId: 'd-cc' },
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
}

export type KpiType = 'quantitative' | 'soft_skill'
export type KpiSource = 'odoo' | 'excel' | 'not_recorded'
export type KpiCycle = 'monthly' | 'quarterly' | 'half_year' | 'yearly'

export const KPI_SOURCE_LABEL: Record<KpiSource, Bi> = {
  odoo: { en: 'Odoo', ar: 'Odoo' },
  excel: { en: 'Excel upload', ar: 'رفع ملف Excel' },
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
  k('k1', 'j-agent', 'Deals closed', 'الصفقات المغلقة', 'quantitative', 40, O_REV, 4, 'deals', 'monthly', 'odoo'),
  k(
    'k2',
    'j-agent',
    'Leads contacted within 1 hour',
    'العملاء المحتملون الذين تم التواصل معهم خلال ساعة',
    'quantitative',
    25,
    O_CX,
    90,
    '%',
    'monthly',
    'excel',
  ),
  k('k3', 'j-agent', 'Communication skills', 'مهارات التواصل', 'soft_skill', 20, O_CX, 4, '/5', 'quarterly', 'odoo'),
  k('k4', 'j-agent', 'Product knowledge', 'المعرفة بالمنتج', 'soft_skill', 15, O_CX, 4, '/5', 'quarterly', 'odoo'),
  k('k5', 'j-lease', 'Leases signed', 'عقود الإيجار الموقعة', 'quantitative', 40, O_REV, 8, 'leases', 'monthly', 'odoo'),
  k('k6', 'j-lease', 'Renewal rate', 'نسبة التجديد', 'quantitative', 30, O_REV, 75, '%', 'quarterly', 'excel'),
  k('k7', 'j-lease', 'Attitude', 'السلوك', 'soft_skill', 30, O_PEOPLE, 4, '/5', 'half_year', 'odoo'),
  k('k8', 'j-cc', 'Calls handled per day', 'المكالمات اليومية', 'quantitative', 30, O_EFF, 60, 'calls', 'monthly', 'odoo'),
  k('k9', 'j-cc', 'QA score', 'درجة الجودة', 'quantitative', 40, O_CX, 85, '%', 'monthly', 'excel'),
  k('k10', 'j-cc', 'Engagement with people', 'التفاعل مع الناس', 'soft_skill', 30, O_PEOPLE, 4, '/5', 'quarterly', 'not_recorded'),
  k('k11', 'j-as', 'Maintenance closed on time', 'الصيانة المغلقة في موعدها', 'quantitative', 50, O_CX, 90, '%', 'monthly', 'odoo'),
  k('k12', 'j-as', 'Customer handling', 'التعامل مع العملاء', 'soft_skill', 50, O_CX, 4, '/5', 'quarterly', 'odoo'),
  k('k13', 'j-ss', 'Requests answered same day', 'الطلبات المجابة في نفس اليوم', 'quantitative', 60, O_EFF, 95, '%', 'monthly', 'not_recorded'),
  k('k14', 'j-ss', 'Communication skills', 'مهارات التواصل', 'soft_skill', 40, O_PEOPLE, 4, '/5', 'half_year', 'odoo'),
  k('k15', 'j-rec', 'Time to hire', 'وقت التوظيف', 'quantitative', 50, O_EFF, 30, 'days', 'monthly', 'odoo', false),
  k('k16', 'j-rec', 'Hires against target', 'التعيينات مقابل الهدف', 'quantitative', 50, O_PEOPLE, 100, '%', 'monthly', 'odoo'),
  k('k17', 'j-pur', 'Discount negotiated', 'الخصم المتفاوض عليه', 'quantitative', 50, O_EFF, 8, '%', 'quarterly', 'excel'),
  k('k18', 'j-pur', 'Delivery on time', 'التسليم في الموعد', 'quantitative', 50, O_EFF, 95, '%', 'monthly', 'excel'),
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

function build() {
  const rng = seededRandom(29_1126)
  const employees: HrEmployee[] = []
  let n = 0
  for (const env of ENVS) {
    for (const j of JOBS) {
      // PSI Assets has leasing, not sales; PSI-AI is small
      if (env === 'ast' && j.id === 'j-agent') continue
      if (env !== 'ast' && j.id === 'j-lease' && env !== 'dub') continue
      const count = env === 'ai' ? intBetween(rng, 1, 3) : j.id === 'j-agent' || j.id === 'j-cc' ? intBetween(rng, 8, 14) : intBetween(rng, 2, 5)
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
        })
      }
    }
  }
  const scores: KpiScore[] = []
  for (const e of employees) {
    if (!e.active) continue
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
export const EMPLOYEES: HrEmployee[] = SAMPLE.employees
export const KPI_SCORES: KpiScore[] = SAMPLE.scores
export const departmentOf = (id: string) => DEPARTMENTS.find((d) => d.id === id)!
export const jobOf = (id: string) => JOBS.find((j) => j.id === id)!
