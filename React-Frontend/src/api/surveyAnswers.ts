import type { Bi, EnvId, ProductId } from '../types'
import type { SurveyResponse } from '../services/surveyResponses'

/**
 * 29 Nov: survey answers on the server (GET /surveys/responses; CX only, as the answers carry the customer). The screens keep their
 * row shape; these two functions convert between it and the server's (PsiCx.Domain SurveyResponse).
 */
export interface ServerAnswer {
  id: string
  personId: string
  product: ProductId
  envId: EnvId
  measure: 'nps' | 'csat' | 'ces'
  score: number
  scale: number
  source: string
  at: string
  comment?: string | null
  commentAr?: string | null
  touchpoint?: Bi | null
  digital?: boolean
  handledBy?: string | null
  unit?: string | null
  moment?: Bi | null
  reason?: SurveyResponse['reason'] | null
  customer?: SurveyResponse['customer'] | null
  surveyName?: Bi | null
  surveyRule?: Bi | null
  channel?: string | null
  followUp?: SurveyResponse['followUp'] | null
}

const NO_ENV: ProductId[] = ['cl', 'to', 'ev']
const empty: Bi = { en: '', ar: '' }
const SOURCE: Record<string, string> = { whatsapp: 'whatsapp', email: 'email', app: 'app', website: 'website', web: 'website', call: 'call', ivr: 'ivr', branch: 'branch' }

/** Promoter, passive, detractor (NPS 9–10 / 7–8; CSAT 4–5 / 3; CES on 7: 6–7 / 4–5), as the sample builds them. */
export function groupOf(measure: ServerAnswer['measure'], score: number, scale = 7): SurveyResponse['group'] {
  if (measure === 'nps') return score >= 9 ? 'promoter' : score >= 7 ? 'passive' : 'detractor'
  if (measure === 'csat') return score >= 4 ? 'promoter' : score === 3 ? 'passive' : 'detractor'
  const s = scale === 5 ? Math.round((score / 5) * 7) : score
  return s >= 6 ? 'promoter' : s >= 4 ? 'passive' : 'detractor'
}

export function answerFromServer(a: ServerAnswer): SurveyResponse {
  return {
    id: a.id,
    answeredAt: a.at,
    instrument: a.measure,
    score: a.score,
    group: groupOf(a.measure, a.score, a.scale),
    surveyName: a.surveyName ?? { en: a.measure.toUpperCase(), ar: a.measure.toUpperCase() },
    surveyRule: a.surveyRule ?? empty,
    moment: a.moment ?? empty,
    product: a.product,
    envId: NO_ENV.includes(a.product) ? undefined : a.envId,
    channel: a.channel ?? a.source,
    comment: a.comment ? { en: a.comment, ar: a.commentAr ?? a.comment } : undefined,
    customer: a.customer ?? {
      crmId: a.personId,
      name: '',
      mobile: '',
      email: '',
      age: 0,
      gender: 'male',
      nationality: empty,
      type: empty,
      persona: empty,
      vip: false,
      language: 'en',
    },
    handledBy: a.handledBy ?? undefined,
    touchpoint: a.touchpoint ?? empty,
    digital: a.digital || undefined,
    unit: a.unit ?? '',
    followUp: a.followUp ?? undefined,
    reason: a.reason ?? undefined,
  }
}

/** The screens' row in the server's shape (for the one-time import). */
export function answerToServer(r: SurveyResponse): ServerAnswer {
  return {
    id: r.id,
    personId: r.customer.crmId,
    product: r.product,
    envId: r.envId ?? 'dub',
    measure: r.instrument,
    score: r.score,
    scale: r.instrument === 'nps' ? 10 : r.instrument === 'csat' ? 5 : 7,
    source: SOURCE[r.channel.toLowerCase()] ?? 'survey',
    at: r.answeredAt,
    comment: r.comment?.en ?? null,
    commentAr: r.comment?.ar ?? null,
    touchpoint: r.touchpoint,
    digital: !!r.digital,
    handledBy: r.handledBy ?? null,
    unit: r.unit || null,
    moment: r.moment,
    reason: r.reason ?? null,
    customer: r.customer,
    surveyName: r.surveyName,
    surveyRule: r.surveyRule,
    channel: r.channel,
    followUp: r.followUp ?? null,
  }
}
