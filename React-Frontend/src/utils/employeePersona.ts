import type { Bi } from '../types'
import type { HrEmployee, HrKpi, KpiScore } from '../data/hrPeople'
import type { SkillLevel, HrSkill } from '../data/hrProfile'

/**
 * Employee personas (29 Nov, owner): a performance pattern per employee, built only from work data (KPI results, skill levels against
 * the job's target, the trend over the months). It is not a personality profile. The HR director uses it to choose who to recognise,
 * coach or train. The first rule that matches wins, in the order of PERSONA_ORDER.
 */
export type PersonaId = 'star' | 'numbers' | 'relationship' | 'rising' | 'slipping' | 'support' | 'steady' | 'no_data'

export const PERSONA_ORDER: PersonaId[] = ['no_data', 'star', 'support', 'rising', 'slipping', 'numbers', 'relationship', 'steady']

export const PERSONAS: Record<PersonaId, { name: Bi; rule: Bi; action: Bi; tone: 'success' | 'info' | 'warning' | 'danger' | 'neutral' }> = {
  star: {
    name: { en: 'Star performer', ar: 'أداء متميز' },
    rule: { en: 'Results 90% or more and skills at or above the job target.', ar: 'النتائج 90% أو أكثر والمهارات عند مستوى الوظيفة أو أعلى.' },
    action: { en: 'Recognise; consider as a buddy or trainer for new joiners.', ar: 'التقدير؛ ترشيحه كمرافق أو مدرب للموظفين الجدد.' },
    tone: 'success',
  },
  numbers: {
    name: { en: 'Results-driven', ar: 'يركّز على النتائج' },
    rule: { en: 'Results 90% or more, skills below the job target.', ar: 'النتائج 90% أو أكثر، والمهارات دون مستوى الوظيفة.' },
    action: {
      en: 'Soft-skills coaching (communication, complaint handling) to protect the customer experience.',
      ar: 'تدريب على المهارات الشخصية (التواصل، التعامل مع الشكاوى) لحماية تجربة العملاء.',
    },
    tone: 'info',
  },
  relationship: {
    name: { en: 'Relationship builder', ar: 'بانٍ للعلاقات' },
    rule: { en: 'Skills at or above target, results below 80%.', ar: 'المهارات عند المستوى أو أعلى، والنتائج دون 80%.' },
    action: {
      en: 'Coach on conversion and follow-up discipline; pair with a star performer.',
      ar: 'تدريب على التحويل والانضباط في المتابعة؛ ربطه بزميل متميز.',
    },
    tone: 'info',
  },
  rising: {
    name: { en: 'Rising', ar: 'في تحسّن' },
    rule: { en: 'Results up 8 points or more from the first month to the last.', ar: 'النتائج ارتفعت 8 نقاط أو أكثر من أول شهر لآخر شهر.' },
    action: { en: 'Keep the momentum: acknowledge and keep the current coaching.', ar: 'الحفاظ على الزخم: التقدير والاستمرار في التدريب الحالي.' },
    tone: 'success',
  },
  slipping: {
    name: { en: 'Slipping', ar: 'في تراجع' },
    rule: { en: 'Results down 8 points or more from the first month to the last.', ar: 'النتائج انخفضت 8 نقاط أو أكثر من أول شهر لآخر شهر.' },
    action: {
      en: 'Manager check-in this month to find the cause before it shows to customers.',
      ar: 'جلسة مع المدير هذا الشهر لمعرفة السبب قبل أن يظهر على العملاء.',
    },
    tone: 'warning',
  },
  support: {
    name: { en: 'Needs support', ar: 'يحتاج إلى دعم' },
    rule: { en: 'Results below 70% and skills below the job target.', ar: 'النتائج دون 70% والمهارات دون مستوى الوظيفة.' },
    action: { en: 'Development plan with L&D and a follow-up at the next appraisal.', ar: 'خطة تطوير مع التعلم والتطوير ومتابعة في التقييم القادم.' },
    tone: 'danger',
  },
  steady: {
    name: { en: 'Steady', ar: 'ثابت' },
    rule: { en: 'None of the above: results and skills around the target.', ar: 'لا شيء مما سبق: النتائج والمهارات حول المستهدف.' },
    action: { en: 'No action needed; normal appraisal.', ar: 'لا إجراء مطلوب؛ التقييم المعتاد.' },
    tone: 'neutral',
  },
  no_data: {
    name: { en: 'Not enough data', ar: 'بيانات غير كافية' },
    rule: { en: 'No KPI results recorded for this employee yet.', ar: 'لا نتائج مؤشرات مسجلة لهذا الموظف بعد.' },
    action: { en: 'Record the KPIs for the job (Odoo or Excel upload).', ar: 'تسجيل مؤشرات الوظيفة (Odoo أو رفع Excel).' },
    tone: 'neutral',
  },
}

export interface EmployeeSignals {
  /** Average quantitative KPI score, 0..100 (capped). */
  results: number | null
  /** Skills: average of level ÷ target × 100. */
  skills: number | null
  /** Last month minus first month, points. */
  trend: number | null
}

export function signalsFor(e: HrEmployee, kpis: HrKpi[], scores: KpiScore[], levels: SkillLevel[], skills: HrSkill[]): EmployeeSignals {
  const quant = new Set(kpis.filter((k) => k.jobId === e.jobId && k.type === 'quantitative').map((k) => k.id))
  const mine = scores.filter((s) => s.employeeRef === e.ref && quant.has(s.kpiId))
  const avg = (xs: number[]) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : null)
  const results = avg(mine.map((s) => Math.min(100, s.score)))
  const periods = [...new Set(mine.map((s) => s.period))].sort()
  const at = (p: string) => avg(mine.filter((s) => s.period === p).map((s) => Math.min(100, s.score)))
  const first = periods.length > 1 ? at(periods[0]) : null
  const last = periods.length > 1 ? at(periods[periods.length - 1]) : null
  const sk = levels
    .filter((l) => l.employeeRef === e.ref)
    .map((l) => {
      const tgt = skills.find((s) => s.id === l.skillId)?.target[e.jobId]
      return tgt ? (l.level / tgt) * 100 : null
    })
    .filter((x): x is number => x !== null)
  return { results, skills: avg(sk), trend: first !== null && last !== null ? Math.round(last - first) : null }
}

export function personaOf(s: EmployeeSignals): PersonaId {
  if (s.results === null) return 'no_data'
  const skillsOk = s.skills === null || s.skills >= 100
  if (s.results >= 90 && skillsOk) return 'star'
  if (s.results < 70 && !skillsOk) return 'support'
  if (s.trend !== null && s.trend >= 8) return 'rising'
  if (s.trend !== null && s.trend <= -8) return 'slipping'
  if (s.results >= 90) return 'numbers'
  if (skillsOk && s.skills !== null && s.results < 80) return 'relationship'
  return 'steady'
}
