import { useSyncExternalStore } from 'react'
import type { Bi, ProductId } from '../types'
import { sharedStorage } from '../api/sharedStorage'

/**
 * Mystery shopper checklists built in the portal (29 Nov, owner): dynamic forms with scoring, conditions (a question shows only after a
 * given answer to an earlier one), several answer types and file attachments. The CX team creates and submits drafts; the CX manager
 * approves and publishes (or creates and publishes directly). Editing a published checklist makes a new version; visits already done
 * stay on the version they used. Scenarios are created the same way.
 *
 * Prototype: kept in this browser's sharedStorage. The three checklists that came with the portal stay as they are (copy one to start).
 */
export type QuestionType = 'single' | 'multi' | 'dropdown' | 'yesno' | 'rating' | 'text' | 'file'

export const QUESTION_TYPE_LABEL: Record<QuestionType, Bi> = {
  single: { en: 'One choice', ar: 'اختيار واحد' },
  multi: { en: 'Checklist (several choices)', ar: 'قائمة تحقق (عدة اختيارات)' },
  dropdown: { en: 'Drop-down menu', ar: 'قائمة منسدلة' },
  yesno: { en: 'Yes / No', ar: 'نعم / لا' },
  rating: { en: 'Rating 1 to 5', ar: 'تقييم من 1 إلى 5' },
  text: { en: 'Free text', ar: 'نص حر' },
  file: { en: 'Attach files (photo, document, recording)', ar: 'إرفاق ملفات (صورة، مستند، تسجيل)' },
}

/** Types whose options carry a score. */
export const HAS_OPTIONS: QuestionType[] = ['single', 'multi', 'dropdown']
/** Types that can be scored at all (text and file never are). */
export const SCORABLE: QuestionType[] = ['single', 'multi', 'dropdown', 'yesno', 'rating']

export interface QuestionOption {
  id: string
  label: Bi
  /** Share of the question's weight this answer earns, 0 to 100. For a checklist (multi), the shares of the ticked options add up, capped at 100. */
  score: number
  /** Choosing it is a critical failure (only on a critical question). */
  fails?: boolean
}

export interface MsQuestion {
  id: string
  text: Bi
  type: QuestionType
  options?: QuestionOption[]
  /** Share of the checklist's score, in %. 0 for an unscored question. Scored questions add up to 100. */
  weight: number
  critical: boolean
  required: boolean
  /** Shown only when an earlier question was answered with one of these options (yes/no uses 'yes' / 'no'). */
  showIf?: { questionId: string; optionIds: string[] }
  /** For a file question: what to attach. */
  accept?: ('photo' | 'document' | 'audio')[]
  /** Optional link to a standard in the standards register. */
  standardId?: string
}

export type BuilderStatus = 'draft' | 'pending' | 'published' | 'sent_back' | 'retired'

export const BUILDER_STATUS_LABEL: Record<BuilderStatus, Bi> = {
  draft: { en: 'Draft', ar: 'مسودة' },
  pending: { en: 'Waiting for approval', ar: 'بانتظار الموافقة' },
  published: { en: 'Published', ar: 'منشورة' },
  sent_back: { en: 'Sent back', ar: 'أُعيدت' },
  retired: { en: 'Replaced by a newer version', ar: 'استُبدلت بنسخة أحدث' },
}

export type MsChannel = 'digital' | 'phone' | 'branch' | 'email' | 'app' | 'viewing'
export const MS_CHANNEL_LABEL: Record<MsChannel, Bi> = {
  digital: { en: 'WhatsApp, web or social', ar: 'واتساب أو الموقع أو التواصل الاجتماعي' },
  phone: { en: 'Phone or AI call', ar: 'هاتف أو مكالمة ذكاء اصطناعي' },
  branch: { en: 'Branch or gallery visit', ar: 'زيارة فرع أو معرض' },
  email: { en: 'Email', ar: 'بريد إلكتروني' },
  app: { en: 'The app', ar: 'التطبيق' },
  viewing: { en: 'Unit viewing', ar: 'معاينة وحدة' },
}

export interface BuiltChecklist {
  id: string
  /** Same for every version of one checklist. */
  familyId: string
  version: number
  name: Bi
  product: ProductId
  channel: MsChannel
  status: BuilderStatus
  questions: MsQuestion[]
  createdBy: string
  updatedAt: string
  submittedBy?: string
  decidedBy?: string
  decidedAt?: string
  note?: string
}

export interface BuiltScenario {
  id: string
  title: Bi
  tests: Bi
  channel: MsChannel
  status: BuilderStatus
  createdBy: string
  decidedBy?: string
  note?: string
}

/** How a task reaches the shopper. */
export type DeliveryMode = 'wa_flow' | 'wa_link' | 'sms_link' | 'email_link' | 'portal'
export const DELIVERY_LABEL: Record<DeliveryMode, Bi> = {
  wa_flow: { en: 'WhatsApp: fill it in the chat (Meta template and flow)', ar: 'واتساب: تعبئتها داخل المحادثة (قالب ونموذج ميتا)' },
  wa_link: { en: 'WhatsApp: a link to the portal (Meta template)', ar: 'واتساب: رابط إلى البوابة (قالب ميتا)' },
  sms_link: { en: 'SMS: a link to the portal', ar: 'رسالة نصية: رابط إلى البوابة' },
  email_link: { en: 'Email: a link to the portal', ar: 'بريد إلكتروني: رابط إلى البوابة' },
  portal: { en: 'Portal access: the shopper signs in and finds it', ar: 'الدخول إلى البوابة: يدخل المتسوق ويجدها' },
}

interface State {
  checklists: BuiltChecklist[]
  scenarios: BuiltScenario[]
}
const KEY = 'psicx.msBuilder'
function read(): State {
  try {
    const raw = sharedStorage.getItem(KEY)
    if (raw) return { checklists: [], scenarios: [], ...(JSON.parse(raw) as Partial<State>) }
  } catch {
    /* storage unavailable */
  }
  return { checklists: [], scenarios: [] }
}
let state = read()
const listeners = new Set<() => void>()
function write(next: State) {
  state = next
  try {
    sharedStorage.setItem(KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}
const subscribe = (l: () => void) => {
  listeners.add(l)
  return () => listeners.delete(l)
}
export function useMsBuilder(): State {
  return useSyncExternalStore(
    subscribe,
    () => state,
    () => state,
  )
}
export const newId = (p: string) => `${p}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`

export function saveChecklist(c: BuiltChecklist) {
  const others = state.checklists.filter((x) => x.id !== c.id)
  write({ ...state, checklists: [{ ...c, updatedAt: new Date().toISOString() }, ...others] })
}

/** Publishing retires the family's previous published version. */
export function publishChecklist(id: string, by: string) {
  const c = state.checklists.find((x) => x.id === id)
  if (!c) return
  const at = new Date().toISOString()
  write({
    ...state,
    checklists: state.checklists.map((x) =>
      x.id === id
        ? { ...x, status: 'published', decidedBy: by, decidedAt: at, note: undefined }
        : x.familyId === c.familyId && x.status === 'published'
          ? { ...x, status: 'retired' }
          : x,
    ),
  })
}

export function sendBackChecklist(id: string, by: string, note: string) {
  write({
    ...state,
    checklists: state.checklists.map((x) => (x.id === id ? { ...x, status: 'sent_back', decidedBy: by, decidedAt: new Date().toISOString(), note } : x)),
  })
}

export function deleteDraft(id: string) {
  write({ ...state, checklists: state.checklists.filter((x) => x.id !== id || x.status === 'published' || x.status === 'retired') })
}

export function saveScenario(s: BuiltScenario) {
  write({ ...state, scenarios: [s, ...state.scenarios.filter((x) => x.id !== s.id)] })
}
