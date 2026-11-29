import { useSyncExternalStore } from 'react'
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
    action: { en: 'Link the employee to the system that records the KPIs (Odoo or the CRM).', ar: 'ربط الموظف بالنظام الذي يسجّل المؤشرات (Odoo أو CRM).' },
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

/** The persona lines (backend setting `hr_persona_thresholds`), adjustable by the HR director, the Super admin and the Admin. */
export interface PersonaThresholds {
  /** Results at or above: star performer / results-driven. */
  high: number
  /** Results below: needs support (with a skills gap). */
  low: number
  /** Results below: relationship builder (with skills at target). */
  gap: number
  /** Trend points up or down: rising / slipping. */
  trend: number
  /** Skills vs target at or above: "at target". */
  skills: number
}
export const DEFAULT_THRESHOLDS: PersonaThresholds = { high: 90, low: 70, gap: 80, trend: 8, skills: 100 }

/** Backend rule: no skill levels counts as below target for "needs support"; a star needs skills at target or none recorded. */
export function personaOf(s: EmployeeSignals, th: PersonaThresholds = DEFAULT_THRESHOLDS): PersonaId {
  if (s.results === null) return 'no_data'
  const atTarget = s.skills !== null && s.skills >= th.skills
  if (s.results >= th.high && (s.skills === null || atTarget)) return 'star'
  if (s.results < th.low && !atTarget) return 'support'
  if (s.trend !== null && s.trend >= th.trend) return 'rising'
  if (s.trend !== null && s.trend <= -th.trend) return 'slipping'
  if (s.results >= th.high) return 'numbers'
  if (atTarget && s.results < th.gap) return 'relationship'
  return 'steady'
}

/** The rule of a persona with the thresholds in force. */
export function personaRule(id: PersonaId, th: PersonaThresholds = DEFAULT_THRESHOLDS): Bi {
  switch (id) {
    case 'star':
      return {
        en: `Results ${th.high}% or more and skills at or above the job target.`,
        ar: `النتائج ${th.high}% أو أكثر والمهارات عند مستوى الوظيفة أو أعلى.`,
      }
    case 'numbers':
      return { en: `Results ${th.high}% or more, skills below the job target.`, ar: `النتائج ${th.high}% أو أكثر، والمهارات دون مستوى الوظيفة.` }
    case 'relationship':
      return { en: `Skills at or above target, results below ${th.gap}%.`, ar: `المهارات عند المستوى أو أعلى، والنتائج دون ${th.gap}%.` }
    case 'rising':
      return {
        en: `Results up ${th.trend} points or more from the first month to the last.`,
        ar: `النتائج ارتفعت ${th.trend} نقاط أو أكثر من أول شهر لآخر شهر.`,
      }
    case 'slipping':
      return {
        en: `Results down ${th.trend} points or more from the first month to the last.`,
        ar: `النتائج انخفضت ${th.trend} نقاط أو أكثر من أول شهر لآخر شهر.`,
      }
    case 'support':
      return { en: `Results below ${th.low}% and skills below the job target.`, ar: `النتائج دون ${th.low}% والمهارات دون مستوى الوظيفة.` }
    default:
      return PERSONAS[id].rule
  }
}

/** The longer explanation shown when a persona is opened: who these employees are, why the line sits where it does, what to do. */
export const PERSONA_DETAIL: Record<PersonaId, { who: Bi; why: Bi; actions: Bi[] }> = {
  star: {
    who: {
      en: 'They hit their numbers and have the skills the job needs. Customers get both the result and the right experience.',
      ar: 'يحققون أرقامهم ويملكون المهارات التي تحتاجها الوظيفة. العميل يحصل على النتيجة وعلى التجربة الصحيحة معاً.',
    },
    why: {
      en: '90% of target is the line most PSI KPIs treat as "achieved" (a full 100% every month is rare across a team). Skills at 100% means every skill is at or above the level the job asks for, so the result does not come at the customer\'s expense.',
      ar: '90% من المستهدف هو الحد الذي تعتبره أغلب مؤشرات PSI "متحققاً" (تحقيق 100% كل شهر نادر على مستوى الفريق). والمهارات عند 100% تعني أن كل مهارة عند المستوى المطلوب للوظيفة أو أعلى، فلا تأتي النتيجة على حساب العميل.',
    },
    actions: [
      { en: 'Recognise them (employee of the month, a note from the director).', ar: 'تقديرهم (موظف الشهر، رسالة من المدير).' },
      {
        en: 'Use them as buddies for new joiners and as trainers in L&D sessions.',
        ar: 'الاستعانة بهم كمرافقين للموظفين الجدد ومدربين في جلسات التعلم والتطوير.',
      },
      { en: 'Watch retention: they are the first to be approached by competitors.', ar: 'الانتباه للاحتفاظ بهم: هم أول من يتواصل معهم المنافسون.' },
    ],
  },
  numbers: {
    who: {
      en: 'They deliver the numbers, but at least one customer skill is below what the job needs. Results today, complaints or detractors tomorrow.',
      ar: 'يحققون الأرقام، لكن مهارة واحدة على الأقل من مهارات التعامل مع العميل دون المطلوب. نتائج اليوم، وشكاوى أو عملاء غير راضين غداً.',
    },
    why: {
      en: 'Same 90% result line as the star performer; the difference is the skills check. This is the persona most linked to customer complaints, so it is kept apart from "star".',
      ar: 'نفس حد النتائج 90% مثل الأداء المتميز؛ الفرق في فحص المهارات. هذا النمط هو الأكثر ارتباطاً بشكاوى العملاء، لذلك فُصل عن "المتميز".',
    },
    actions: [
      { en: 'Targeted soft-skills coaching on the skill that is short (see the profile).', ar: 'تدريب موجّه على المهارة الناقصة (راجع ملف الموظف).' },
      { en: 'Cross-check with CX detractors and complaints for this employee.', ar: 'مقارنة مع العملاء غير الراضين والشكاوى الخاصة بهذا الموظف.' },
    ],
  },
  relationship: {
    who: {
      en: 'Good with customers and strong on skills, but the results do not follow: deals or leases are not closing.',
      ar: 'جيدون مع العملاء وأقوياء في المهارات، لكن النتائج لا تتبع: الصفقات أو العقود لا تُغلق.',
    },
    why: {
      en: 'Skills at or above target, results under 80%. 80% (not 90%) keeps this to a real gap, not an employee just below the achieved line.',
      ar: 'المهارات عند المستوى أو أعلى، والنتائج دون 80%. اختيار 80% (لا 90%) يُبقي النمط للفجوة الحقيقية، لا لموظف أقل بقليل من حد التحقق.',
    },
    actions: [
      {
        en: 'Coach on closing and follow-up discipline (CRM next steps, response time).',
        ar: 'تدريب على الإغلاق والانضباط في المتابعة (الخطوات التالية في CRM، سرعة الرد).',
      },
      { en: 'Pair with a star performer for a month.', ar: 'ربطه بموظف متميز لمدة شهر.' },
    ],
  },
  rising: {
    who: { en: 'Results improving clearly month after month.', ar: 'نتائج تتحسن بوضوح شهراً بعد شهر.' },
    why: {
      en: 'A change of 8 points or more between the first and the last month is beyond normal month-to-month noise in the sample (about ±4 points).',
      ar: 'تغيّر 8 نقاط أو أكثر بين أول شهر وآخر شهر يتجاوز التذبذب الطبيعي بين الأشهر (حوالي ±4 نقاط).',
    },
    actions: [
      { en: 'Acknowledge the progress; keep the current coaching or plan.', ar: 'تقدير التحسّن؛ الاستمرار في التدريب أو الخطة الحالية.' },
      { en: 'Check what changed (new manager, training) and repeat it for others.', ar: 'معرفة ما الذي تغيّر (مدير جديد، تدريب) وتكراره مع آخرين.' },
    ],
  },
  slipping: {
    who: { en: 'Results falling clearly month after month.', ar: 'نتائج تتراجع بوضوح شهراً بعد شهر.' },
    why: {
      en: 'The mirror of "rising": a drop of 8 points or more. It comes before "results-driven" and "relationship builder" because a falling trend needs attention first.',
      ar: 'عكس "في تحسّن": انخفاض 8 نقاط أو أكثر. يأتي قبل "يركّز على النتائج" و"بانٍ للعلاقات" لأن الاتجاه الهابط يحتاج انتباهاً أولاً.',
    },
    actions: [
      { en: 'A check-in with the direct manager this month to find the cause.', ar: 'جلسة مع المدير المباشر هذا الشهر لمعرفة السبب.' },
      { en: 'Look at workload, leads received and any environment move.', ar: 'مراجعة حجم العمل، والعملاء المحتملين المستلمين، وأي انتقال بين البيئات.' },
    ],
  },
  support: {
    who: { en: 'Both results and skills are below what the job needs.', ar: 'النتائج والمهارات كلاهما دون ما تحتاجه الوظيفة.' },
    why: {
      en: 'Under 70% of target is well below the achieved line, and together with a skills gap it points to a capability need, not a bad month. Checked right after "star" so it is never hidden by a rising trend.',
      ar: 'أقل من 70% من المستهدف بعيد عن حد التحقق، ومع فجوة في المهارات يشير إلى حاجة في القدرات لا إلى شهر سيئ. يُفحص مباشرة بعد "المتميز" حتى لا يخفيه اتجاه صاعد.',
    },
    actions: [
      { en: 'A development plan with L&D, with dates.', ar: 'خطة تطوير مع التعلم والتطوير، بمواعيد.' },
      {
        en: 'Follow up at the next appraisal; for people on probation, before it ends.',
        ar: 'متابعة في التقييم القادم؛ ولمن هم في فترة التجربة، قبل انتهائها.',
      },
    ],
  },
  steady: {
    who: { en: 'Results and skills around the target, no clear trend.', ar: 'النتائج والمهارات حول المستهدف، دون اتجاه واضح.' },
    why: { en: 'Everyone who matches none of the rules above.', ar: 'كل من لا تنطبق عليه أي قاعدة مما سبق.' },
    actions: [{ en: 'No special action; the normal appraisal cycle.', ar: 'لا إجراء خاص؛ دورة التقييم المعتادة.' }],
  },
  no_data: {
    who: { en: 'No KPI result recorded for them yet.', ar: 'لا نتيجة مؤشرات مسجلة لهم بعد.' },
    why: { en: 'A persona needs results; without them the employee is not classified.', ar: 'النمط يحتاج إلى نتائج؛ بدونها لا يُصنّف الموظف.' },
    actions: [
      {
        en: 'Link the employee to the system that records the KPIs (Odoo or the CRM), or record the KPI in Odoo.',
        ar: 'ربط الموظف بالنظام الذي يسجّل المؤشرات (Odoo أو CRM)، أو تسجيل المؤشر في Odoo.',
      },
    ],
  },
}

/** How the three signals are calculated, shown under every persona. */
export const SIGNALS_EXPLAINED: { name: Bi; how: Bi }[] = [
  {
    name: { en: 'Results', ar: 'النتائج' },
    how: {
      en: 'Average score of the quantitative KPIs of the job over the last 3 months (actual against target, capped at 100%).',
      ar: 'متوسط درجات المؤشرات الكمية للوظيفة خلال آخر 3 أشهر (الفعلي مقابل المستهدف، بحد أقصى 100%).',
    },
  },
  {
    name: { en: 'Skills vs target', ar: 'المهارات مقابل المستهدف' },
    how: {
      en: "For each skill the job needs: the employee's level ÷ the level the job asks for. Averaged. 100% = at target.",
      ar: 'لكل مهارة تحتاجها الوظيفة: مستوى الموظف ÷ المستوى المطلوب للوظيفة. ثم المتوسط. 100% = عند المستهدف.',
    },
  },
  {
    name: { en: 'Trend', ar: 'الاتجاه' },
    how: { en: 'Results in the last month minus results in the first month, in points.', ar: 'نتائج آخر شهر ناقص نتائج أول شهر، بالنقاط.' },
  },
]

const TH_KEY = 'psicx.hrPersonaThresholds'
function readTh(): PersonaThresholds {
  try {
    const raw = localStorage.getItem(TH_KEY)
    if (raw) return { ...DEFAULT_THRESHOLDS, ...(JSON.parse(raw) as Partial<PersonaThresholds>) }
  } catch {
    /* storage unavailable */
  }
  return DEFAULT_THRESHOLDS
}
let th = readTh()
const thListeners = new Set<() => void>()
export function usePersonaThresholds(): PersonaThresholds {
  return useSyncExternalStore(
    (l) => {
      thListeners.add(l)
      return () => thListeners.delete(l)
    },
    () => th,
    () => th,
  )
}
export function savePersonaThresholds(next: PersonaThresholds) {
  th = next
  try {
    localStorage.setItem(TH_KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  thListeners.forEach((l) => l())
}
/** Problems that stop the thresholds from being saved. */
export function validateThresholds(t: PersonaThresholds): boolean {
  return t.low > 0 && t.low < t.gap && t.gap <= t.high && t.high <= 100 && t.trend > 0 && t.trend <= 50 && t.skills >= 50 && t.skills <= 150
}
