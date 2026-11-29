import { useSyncExternalStore } from 'react'
import type { Bi, ProductId } from '../types'
import { sharedStorage } from '../api/sharedStorage'
import { apiEnabled } from '../api/config'
import { boot, SYNC_ERROR_EVENT } from '../api/collections'
import { api } from '../api/client'

/**
 * Mystery shopper checklists built in the portal (29 Nov, owner): dynamic forms with scoring, conditions (a question shows only after a
 * given answer to an earlier one), several answer types and file attachments. The CX team creates and submits drafts; the CX manager
 * approves and publishes (or creates and publishes directly). Editing a published checklist makes a new version; visits already done
 * stay on the version they used. Scenarios are created the same way.
 *
 * 29 Nov: with the backend on, checklists and scenarios live on the server (/ms/checklists, /ms/scenarios), which checks who may
 * submit, approve, send back and publish, validates the checklist and keeps the versions. The screen changes at once, then the server's
 * answer replaces the record; a refusal reloads the list as the server has it. Without the backend: kept in this browser.
 * The three checklists that came with the portal stay as they are (copy one to start).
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
/** The status the server holds for each record, so a save knows whether to create, edit, submit or publish. */
const serverChecklist = new Map<string, BuilderStatus>()
const serverScenario = new Map<string, BuilderStatus>()
function read(): State {
  if (apiEnabled) return fromBoot()
  try {
    const raw = sharedStorage.getItem(KEY)
    if (raw) return { checklists: [], scenarios: [], ...(JSON.parse(raw) as Partial<State>) }
  } catch {
    /* storage unavailable */
  }
  return { checklists: [], scenarios: [] }
}
const listeners = new Set<() => void>()
function write(next: State) {
  state = next
  if (apiEnabled) {
    listeners.forEach((l) => l())
    return
  }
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
  if (apiEnabled) send(() => checklistToServer(c))
}

/** Publishing retires the family's previous published version. */
export function publishChecklist(id: string, by: string) {
  const c = state.checklists.find((x) => x.id === id)
  if (!c) return
  // the server retires the family's previous version too: reload the list after
  if (apiEnabled) send(() => api.post(`/ms/checklists/${enc(id)}/publish`), true)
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
  if (apiEnabled) send(() => api.post<ServerChecklist>(`/ms/checklists/${enc(id)}/send-back`, { note }).then(applyChecklist))
  write({
    ...state,
    checklists: state.checklists.map((x) => (x.id === id ? { ...x, status: 'sent_back', decidedBy: by, decidedAt: new Date().toISOString(), note } : x)),
  })
}

export function deleteDraft(id: string) {
  if (apiEnabled && serverChecklist.has(id)) send(() => api.del(`/ms/checklists/${enc(id)}`).then(() => serverChecklist.delete(id)))
  write({ ...state, checklists: state.checklists.filter((x) => x.id !== id || x.status === 'published' || x.status === 'retired') })
}

export function saveScenario(s: BuiltScenario) {
  write({ ...state, scenarios: [s, ...state.scenarios.filter((x) => x.id !== s.id)] })
  if (apiEnabled) send(() => scenarioToServer(s))
}

// --- the server's copy (29 Nov) ------------------------------------------------------------------------------------------

/** What /ms/checklists returns (PsiCx.Domain MsChecklist): flat language fields, questions with a position. */
export interface ServerChecklist {
  id: string
  familyId: string
  version: number
  nameEn: string
  nameAr: string
  product: ProductId
  channel: MsChannel
  status: BuilderStatus
  createdBy: string
  createdAt: string
  submittedBy?: string | null
  submittedAt?: string | null
  decidedBy?: string | null
  decidedAt?: string | null
  note?: string | null
  questions: {
    id: string
    position: number
    textEn: string
    textAr: string
    type: QuestionType
    options?: { id: string; labelEn: string; labelAr: string; score: number; fails: boolean }[] | null
    weight: number
    critical: boolean
    required: boolean
    showIf?: { questionId: string; optionIds: string[] } | null
    accept?: ('photo' | 'document' | 'audio')[] | null
    standardId?: string | null
  }[]
}
export interface ServerScenario {
  id: string
  titleEn: string
  titleAr: string
  testsEn: string
  testsAr: string
  channel: MsChannel
  status: BuilderStatus
  createdBy: string
  decidedBy?: string | null
  note?: string | null
}

const enc = (x: string) => encodeURIComponent(x)
const opt = <T,>(v: T | null | undefined): T | undefined => (v === null ? undefined : v)

export function checklistFromServer(c: ServerChecklist): BuiltChecklist {
  return {
    id: c.id,
    familyId: c.familyId,
    version: c.version,
    name: { en: c.nameEn, ar: c.nameAr },
    product: c.product,
    channel: c.channel,
    status: c.status,
    createdBy: c.createdBy,
    updatedAt: c.decidedAt ?? c.submittedAt ?? c.createdAt,
    submittedBy: opt(c.submittedBy),
    decidedBy: opt(c.decidedBy),
    decidedAt: opt(c.decidedAt),
    note: opt(c.note),
    questions: [...c.questions]
      .sort((a, b) => a.position - b.position)
      .map((q) => ({
        id: q.id,
        text: { en: q.textEn, ar: q.textAr },
        type: q.type,
        options: q.options ? q.options.map((o) => ({ id: o.id, label: { en: o.labelEn, ar: o.labelAr }, score: o.score, ...(o.fails ? { fails: true } : {}) })) : undefined,
        weight: q.weight,
        critical: q.critical,
        required: q.required,
        showIf: opt(q.showIf),
        accept: opt(q.accept),
        standardId: opt(q.standardId),
      })),
  }
}

export function checklistInput(c: BuiltChecklist) {
  return {
    nameEn: c.name.en,
    nameAr: c.name.ar,
    product: c.product,
    channel: c.channel,
    questions: c.questions.map((q, i) => ({
      id: q.id,
      position: i + 1,
      textEn: q.text.en,
      textAr: q.text.ar,
      type: q.type,
      options: q.options?.map((o) => ({ id: o.id, labelEn: o.label.en, labelAr: o.label.ar, score: Math.round(o.score), fails: !!o.fails })) ?? null,
      weight: Math.round(q.weight),
      critical: q.critical,
      required: q.required,
      showIf: q.showIf ?? null,
      accept: q.accept ?? null,
      standardId: q.standardId ?? null,
    })),
  }
}

export function scenarioFromServer(x: ServerScenario): BuiltScenario {
  return {
    id: x.id,
    title: { en: x.titleEn, ar: x.titleAr },
    tests: { en: x.testsEn, ar: x.testsAr },
    channel: x.channel,
    status: x.status,
    createdBy: x.createdBy,
    decidedBy: opt(x.decidedBy),
    note: opt(x.note),
  }
}
const scenarioInput = (x: BuiltScenario) => ({ titleEn: x.title.en, titleAr: x.title.ar, testsEn: x.tests.en, testsAr: x.tests.ar, channel: x.channel })

function fromBoot(): State {
  const cl = (boot.msChecklists as ServerChecklist[]).map(checklistFromServer)
  const sc = (boot.msScenarios as ServerScenario[]).map(scenarioFromServer)
  serverChecklist.clear()
  serverScenario.clear()
  cl.forEach((c) => serverChecklist.set(c.id, c.status))
  sc.forEach((x) => serverScenario.set(x.id, x.status))
  return { checklists: cl, scenarios: sc }
}

function applyChecklist(raw: ServerChecklist) {
  const c = checklistFromServer(raw)
  serverChecklist.set(c.id, c.status)
  write({ ...state, checklists: state.checklists.some((x) => x.id === c.id) ? state.checklists.map((x) => (x.id === c.id ? c : x)) : [c, ...state.checklists] })
}
function applyScenario(raw: ServerScenario) {
  const x = scenarioFromServer(raw)
  serverScenario.set(x.id, x.status)
  write({ ...state, scenarios: state.scenarios.some((y) => y.id === x.id) ? state.scenarios.map((y) => (y.id === x.id ? x : y)) : [x, ...state.scenarios] })
}

async function reload() {
  const [cl, sc] = await Promise.all([
    api.get<ServerChecklist[]>('/ms/checklists').catch(() => undefined),
    api.get<ServerScenario[]>('/ms/scenarios').catch(() => undefined),
  ])
  if (cl) boot.msChecklists = cl
  if (sc) boot.msScenarios = sc
  write(fromBoot())
}

const isManager = () => boot.me?.roleId === 'cxmgr'
const editable = (st: BuilderStatus | undefined) => st === 'draft' || st === 'sent_back'

/** One save on the server: create (keeping the screen's id) or a new version, or edit; then send for approval if asked. */
async function checklistToServer(c: BuiltChecklist) {
  const held = serverChecklist.get(c.id)
  let saved: ServerChecklist
  if (held === undefined) {
    // a new version of a published checklist starts from the published one on the server, then takes the edits
    const published = state.checklists.find((x) => x.familyId === c.familyId && x.id !== c.id && serverChecklist.get(x.id) === 'published')
    if (c.version > 1 && published) {
      await api.post<ServerChecklist>(`/ms/checklists/${enc(published.id)}/new-version?newId=${enc(c.id)}`)
      saved = await api.put<ServerChecklist>(`/ms/checklists/${enc(c.id)}`, checklistInput(c))
    } else saved = await api.post<ServerChecklist>(`/ms/checklists?id=${enc(c.id)}`, checklistInput(c))
  } else if (editable(held)) saved = await api.put<ServerChecklist>(`/ms/checklists/${enc(c.id)}`, checklistInput(c))
  else return
  applyChecklist(saved)
  // the CX manager publishes directly (the publish call follows); anyone else sends it for approval
  if (c.status === 'pending' && !isManager()) applyChecklist(await api.post<ServerChecklist>(`/ms/checklists/${enc(c.id)}/submit`))
}

async function scenarioToServer(x: BuiltScenario) {
  const held = serverScenario.get(x.id)
  if (held === undefined) applyScenario(await api.post<ServerScenario>(`/ms/scenarios?id=${enc(x.id)}`, scenarioInput(x)))
  else if (editable(held)) applyScenario(await api.put<ServerScenario>(`/ms/scenarios/${enc(x.id)}`, scenarioInput(x)))
  const now = serverScenario.get(x.id)
  if (x.status === 'pending' && editable(now) && !isManager()) applyScenario(await api.post<ServerScenario>(`/ms/scenarios/${enc(x.id)}/submit`))
  if (x.status === 'published' && now !== 'published' && isManager()) applyScenario(await api.post<ServerScenario>(`/ms/scenarios/${enc(x.id)}/publish`))
}

let pending: Promise<void> = Promise.resolve()

/** Resolves once every change sent so far has been answered (tests, and anything that must follow a save). */
export function msBuilderSettled(): Promise<void> {
  return pending
}

function send(call: () => Promise<unknown>, thenReload = false) {
  pending = pending.then(() =>
    call()
      .then(() => (thenReload ? reload() : undefined))
      .catch(async (e: Error & { details?: string[] }) => {
        window.dispatchEvent(new CustomEvent(SYNC_ERROR_EVENT, { detail: { name: 'mystery shopper checklists', message: e.message } }))
        await reload()
      }),
  )
}

// read last, once every helper above is defined
let state = read()
