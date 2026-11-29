import type { Bi } from '../types'
import { HAS_OPTIONS, SCORABLE, type BuiltChecklist, type MsQuestion } from '../data/msBuilder'

/** One answer: option ids for choices, 'yes'/'no', 1-5 for a rating, text, or attached file names. */
export type Answer = string | string[] | number | undefined
export type Answers = Record<string, Answer>

const chosen = (a: Answer): string[] => (Array.isArray(a) ? a : typeof a === 'string' ? [a] : typeof a === 'number' ? [String(a)] : [])

/** A question shows when it has no condition, or the earlier question it depends on is shown and answered with one of the options. */
export function isVisible(q: MsQuestion, all: readonly MsQuestion[], answers: Answers): boolean {
  if (!q.showIf) return true
  const parent = all.find((x) => x.id === q.showIf!.questionId)
  if (!parent || !isVisible(parent, all, answers)) return false
  return chosen(answers[parent.id]).some((v) => q.showIf!.optionIds.includes(v))
}

/** Share (0..1) of a question's weight an answer earns; null when not answered. */
export function answerShare(q: MsQuestion, a: Answer): number | null {
  if (a === undefined || a === '' || (Array.isArray(a) && !a.length)) return null
  if (q.type === 'yesno') return a === 'yes' ? 1 : 0
  if (q.type === 'rating') return typeof a === 'number' ? (a - 1) / 4 : null
  if (HAS_OPTIONS.includes(q.type)) {
    const ids = chosen(a)
    const sum = (q.options ?? []).filter((o) => ids.includes(o.id)).reduce((s, o) => s + o.score, 0)
    return Math.min(100, sum) / 100
  }
  return null
}

/** A critical question fails on "no", a rating of 1 or 2, or an option marked as failing. */
export function failsCritical(q: MsQuestion, a: Answer): boolean {
  if (!q.critical || a === undefined) return false
  if (q.type === 'yesno') return a === 'no'
  if (q.type === 'rating') return typeof a === 'number' && a <= 2
  return (q.options ?? []).some((o) => o.fails && chosen(a).includes(o.id))
}

export interface DynamicScore {
  /** 0..100, over the visible scored questions that were answered; null when none. */
  score: number | null
  criticalFails: number
  /** Required visible questions still empty. */
  missing: string[]
}

/** Hidden questions never count: their weight is left out and the score is rescaled over what was shown. */
export function scoreDynamic(c: Pick<BuiltChecklist, 'questions'>, answers: Answers): DynamicScore {
  let num = 0
  let den = 0
  let criticalFails = 0
  const missing: string[] = []
  for (const q of c.questions) {
    if (!isVisible(q, c.questions, answers)) continue
    const a = answers[q.id]
    const empty = a === undefined || a === '' || (Array.isArray(a) && !a.length)
    if (q.required && empty) missing.push(q.id)
    if (failsCritical(q, a)) criticalFails++
    if (!SCORABLE.includes(q.type) || !q.weight) continue
    const share = answerShare(q, a)
    if (share === null) continue
    den += q.weight
    num += q.weight * share
  }
  return { score: den ? Math.round((100 * num) / den) : null, criticalFails, missing }
}

export interface BuilderProblem {
  questionId?: string
  message: Bi
}

/** What stops a checklist from being submitted or published. */
export function validateChecklist(c: Pick<BuiltChecklist, 'name' | 'questions'>): BuilderProblem[] {
  const out: BuilderProblem[] = []
  if (!c.name.en.trim() && !c.name.ar.trim()) out.push({ message: { en: 'Give the checklist a name.', ar: 'أعطِ القائمة اسماً.' } })
  if (!c.questions.length) out.push({ message: { en: 'Add at least one question.', ar: 'أضف سؤالاً واحداً على الأقل.' } })
  const scored = c.questions.filter((q) => SCORABLE.includes(q.type) && q.weight > 0)
  const total = scored.reduce((s, q) => s + q.weight, 0)
  if (scored.length && total !== 100)
    out.push({ message: { en: `The weights add up to ${total}%; they must add up to 100%.`, ar: `مجموع الأوزان ${total}%؛ يجب أن يكون 100%.` } })
  c.questions.forEach((q, i) => {
    if (!q.text.en.trim() && !q.text.ar.trim()) out.push({ questionId: q.id, message: { en: `Question ${i + 1} has no text.`, ar: `السؤال ${i + 1} بلا نص.` } })
    if (HAS_OPTIONS.includes(q.type) && (q.options ?? []).length < 2)
      out.push({ questionId: q.id, message: { en: `Question ${i + 1} needs at least two answers.`, ar: `السؤال ${i + 1} يحتاج إجابتين على الأقل.` } })
    if (q.showIf) {
      const pi = c.questions.findIndex((x) => x.id === q.showIf!.questionId)
      if (pi < 0 || pi >= i)
        out.push({
          questionId: q.id,
          message: { en: `Question ${i + 1} can only depend on an earlier question.`, ar: `السؤال ${i + 1} يمكن أن يعتمد على سؤال سابق فقط.` },
        })
      else if (!q.showIf.optionIds.length)
        out.push({ questionId: q.id, message: { en: `Question ${i + 1}: choose the answer that shows it.`, ar: `السؤال ${i + 1}: اختر الإجابة التي تُظهره.` } })
    }
  })
  return out
}
