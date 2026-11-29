import { apiEnabled } from '@/api/config'
import { useState } from 'react'
import { Copy, Eye, Pencil, Plus, Trash2 } from 'lucide-react'
import { toast } from 'sonner'
import { useI18n } from '@/i18n'
import { useAuth } from '@/auth/session'
import { useAuditActor } from '@/auth/useAuditActor'
import {
  BUILDER_STATUS_LABEL,
  MS_CHANNEL_LABEL,
  deleteDraft,
  newId,
  publishChecklist,
  saveChecklist,
  saveScenario,
  sendBackChecklist,
  useMsBuilder,
  type BuiltChecklist,
  type BuiltScenario,
  type MsChannel,
  type MsQuestion,
} from '@/data/msBuilder'
import type { MsChecklist, MsScenario } from '@/types'
import { ChecklistBuilder } from './ChecklistBuilder'
import { DynamicForm } from './DynamicForm'
import type { Answers } from '@/utils/msDynamic'
import { SectionCard } from '@/components/common/SectionCard'
import { StatusBadge } from '@/components/common/StatusBadge'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { Dialog, DialogContent, DialogDescription, DialogTitle } from '@/components/ui/dialog'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'

const TONE = { draft: 'neutral', pending: 'warning', published: 'success', sent_back: 'danger', retired: 'neutral' } as const

/** A checklist that came with the portal, as questions, so it can be copied and changed. */
export function fromBuiltIn(c: MsChecklist, by: string): BuiltChecklist {
  const questions: MsQuestion[] = c.items.map((it) => ({
    id: newId('q'),
    text: it.text,
    type: it.type === 'passfail' ? 'yesno' : it.type === 'scale' ? 'rating' : 'text',
    weight: it.type === 'text' ? 0 : it.weight,
    critical: it.critical,
    required: true,
  }))
  const fam = newId('cl')
  return {
    id: `clx-${fam}`,
    familyId: fam,
    version: 1,
    name: { en: `${c.name.en} (copy)`, ar: `${c.name.ar} (نسخة)` },
    product: c.product,
    channel: c.channel.includes('call') || c.channel.includes('phone') ? 'phone' : c.channel.includes('branch') ? 'branch' : 'digital',
    status: 'draft',
    questions,
    createdBy: by,
    updatedAt: new Date().toISOString(),
  }
}

/**
 * The checklists built in the portal (29 Nov, owner), under the three that came with it: waiting for approval (the CX manager approves
 * or sends back), drafts, and published (editing makes a new version). Then the scenarios, created the same way.
 */
export function BuiltChecklists({
  builtIn,
  isManager,
  part = 'checklists',
  builtInScenarios = [],
}: {
  builtIn: MsChecklist[]
  isManager: boolean
  /** 29 Nov (owner): the checklists live on the Checklists tab, the scenarios on their own Scenarios tab. */
  part?: 'checklists' | 'scenarios'
  builtInScenarios?: MsScenario[]
}) {
  const { t, L } = useI18n()
  const { session } = useAuth()
  const { log: logLocal } = useAuditActor()
  // 29 Nov: with the backend on, the server writes these audit lines itself (one line per step, never two)
  const log: typeof logLocal = (...a) => {
    if (!apiEnabled) logLocal(...a)
  }
  const st = useMsBuilder()
  const me = session?.email ?? 'you'
  const [editing, setEditing] = useState<BuiltChecklist | null>(null)
  const [viewing, setViewing] = useState<BuiltChecklist | null>(null)
  const [answers, setAnswers] = useState<Answers>({})
  const [backing, setBacking] = useState<BuiltChecklist | null>(null)
  const [note, setNote] = useState('')
  const [scenario, setScenario] = useState<BuiltScenario | null>(null)

  const blank = (): BuiltChecklist => {
    const fam = newId('cl')
    return {
      id: `clx-${fam}`,
      familyId: fam,
      version: 1,
      name: { en: '', ar: '' },
      product: 're',
      channel: 'digital',
      status: 'draft',
      questions: [],
      createdBy: me,
      updatedAt: new Date().toISOString(),
    }
  }
  const pending = st.checklists.filter((c) => c.status === 'pending')
  const drafts = st.checklists.filter((c) => c.status === 'draft' || c.status === 'sent_back')
  const published = st.checklists.filter((c) => c.status === 'published')

  function onSave(c: BuiltChecklist, action: 'draft' | 'submit' | 'publish') {
    if (action === 'publish') {
      saveChecklist({ ...c, status: 'pending' })
      publishChecklist(c.id, me)
      log('action', {
        en: `Published mystery shopper checklist "${c.name.en || c.name.ar}" v${c.version}`,
        ar: `نشر قائمة التسوق السري «${c.name.ar || c.name.en}» النسخة ${c.version}`,
      })
      toast.success(t('Published. It is in Distribution now.', 'نُشرت. أصبحت في التوزيع الآن.'))
    } else if (action === 'submit') {
      saveChecklist({ ...c, status: 'pending', submittedBy: me, note: undefined })
      log('action', {
        en: `Sent checklist "${c.name.en || c.name.ar}" v${c.version} for approval`,
        ar: `أرسل القائمة «${c.name.ar || c.name.en}» النسخة ${c.version} للموافقة`,
      })
      toast.success(t('Sent to the CX manager for approval.', 'أُرسلت إلى مدير تجربة العملاء للموافقة.'))
    } else {
      saveChecklist({ ...c, status: c.status === 'sent_back' ? 'sent_back' : 'draft' })
      toast.success(t('Draft saved.', 'حُفظت المسودة.'))
    }
    setEditing(null)
  }

  const newVersion = (c: BuiltChecklist): BuiltChecklist => ({
    ...c,
    id: `clx-${c.familyId}-v${c.version + 1}`,
    version: c.version + 1,
    status: 'draft',
    createdBy: me,
    decidedBy: undefined,
    decidedAt: undefined,
    note: undefined,
    questions: c.questions.map((q) => ({ ...q })),
  })

  const row = (c: BuiltChecklist, actions: React.ReactNode) => (
    <li key={c.id} className="row-divider flex flex-col gap-2 py-3 sm:flex-row sm:items-center sm:justify-between">
      <span className="flex min-w-0 flex-col">
        <span className="font-medium text-foreground">{L(c.name) || t('(no name yet)', '(بلا اسم بعد)')}</span>
        <span className="text-xs text-muted-foreground">
          v{c.version} · {L(MS_CHANNEL_LABEL[c.channel])} · {t(`${c.questions.length} questions`, `${c.questions.length} أسئلة`)} · {c.createdBy}
        </span>
        {c.status === 'sent_back' && c.note && <span className="text-xs text-(--status-error-text)">“{c.note}”</span>}
      </span>
      <span className="flex flex-wrap items-center gap-2">
        <StatusBadge tone={TONE[c.status]}>{L(BUILDER_STATUS_LABEL[c.status])}</StatusBadge>
        <Button
          size="sm"
          variant="ghost"
          onClick={() => {
            setAnswers({})
            setViewing(c)
          }}
        >
          <Eye aria-hidden />
          {t('Preview', 'معاينة')}
        </Button>
        {actions}
      </span>
    </li>
  )

  return (
    <div className="flex flex-col gap-4">
      {part === 'checklists' && (
        <SectionCard
          title={t('Checklists built in the portal', 'القوائم المبنية في البوابة')}
          description={
            isManager
              ? t(
                  'Create, copy one that came with the portal, or approve what the team sent.',
                  'أنشئ قائمة، أو انسخ قائمة جاءت مع البوابة، أو وافق على ما أرسله الفريق.',
                )
              : t('Create a draft and send it to the CX manager for approval.', 'أنشئ مسودة وأرسلها إلى مدير تجربة العملاء للموافقة.')
          }
          actions={
            <span className="flex flex-wrap gap-2">
              <Select
                onValueChange={(id) =>
                  setEditing(
                    fromBuiltIn(
                      builtIn.find((b) => b.id === id)!,
                      me,
                    ),
                  )
                }
              >
                <SelectTrigger className="h-9 min-w-44" aria-label={t('Copy a checklist', 'انسخ قائمة')}>
                  <Copy aria-hidden className="size-4" />
                  <SelectValue placeholder={t('Copy a checklist', 'انسخ قائمة')} />
                </SelectTrigger>
                <SelectContent>
                  {builtIn.map((b) => (
                    <SelectItem key={b.id} value={b.id}>
                      {L(b.name)}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <Button size="sm" onClick={() => setEditing(blank())}>
                <Plus aria-hidden />
                {t('New checklist', 'قائمة جديدة')}
              </Button>
            </span>
          }
        >
          {!pending.length && !drafts.length && !published.length ? (
            <p className="text-sm text-muted-foreground">
              {t('None yet. Start with “New checklist” or copy one.', 'لا شيء بعد. ابدأ بـ «قائمة جديدة» أو انسخ واحدة.')}
            </p>
          ) : (
            <div className="flex flex-col gap-4">
              {pending.length > 0 && (
                <div>
                  <h3 className="label-style">{t('Waiting for approval', 'بانتظار الموافقة')}</h3>
                  <ul>
                    {pending.map((c) =>
                      row(
                        c,
                        isManager && (
                          <>
                            <Button
                              size="sm"
                              onClick={() => {
                                publishChecklist(c.id, me)
                                log('action', {
                                  en: `Approved and published checklist "${c.name.en || c.name.ar}" v${c.version}`,
                                  ar: `وافق ونشر القائمة «${c.name.ar || c.name.en}» النسخة ${c.version}`,
                                })
                                toast.success(t('Approved and published.', 'تمت الموافقة والنشر.'))
                              }}
                            >
                              {t('Approve and publish', 'موافقة ونشر')}
                            </Button>
                            <Button
                              size="sm"
                              variant="outline"
                              onClick={() => {
                                setNote('')
                                setBacking(c)
                              }}
                            >
                              {t('Send back', 'إعادة')}
                            </Button>
                          </>
                        ),
                      ),
                    )}
                  </ul>
                </div>
              )}
              {drafts.length > 0 && (
                <div>
                  <h3 className="label-style">{t('Drafts', 'المسودات')}</h3>
                  <ul>
                    {drafts.map((c) =>
                      row(
                        c,
                        <>
                          <Button size="sm" variant="outline" onClick={() => setEditing(c)}>
                            <Pencil aria-hidden />
                            {t('Edit', 'تعديل')}
                          </Button>
                          <Button size="icon" variant="ghost" aria-label={t('Delete draft', 'حذف المسودة')} onClick={() => deleteDraft(c.id)}>
                            <Trash2 />
                          </Button>
                        </>,
                      ),
                    )}
                  </ul>
                </div>
              )}
              {published.length > 0 && (
                <div>
                  <h3 className="label-style">{t('Published', 'المنشورة')}</h3>
                  <ul>
                    {published.map((c) =>
                      row(
                        c,
                        <Button size="sm" variant="outline" onClick={() => setEditing(newVersion(c))}>
                          <Pencil aria-hidden />
                          {t('New version', 'نسخة جديدة')}
                        </Button>,
                      ),
                    )}
                  </ul>
                </div>
              )}
            </div>
          )}
        </SectionCard>
      )}

      {part === 'scenarios' && builtInScenarios.length > 0 && (
        <SectionCard title={t('Scenarios that came with the portal', 'السيناريوهات التي جاءت مع البوابة')}>
          <ul>
            {builtInScenarios.map((s) => (
              <li key={s.id} className="row-divider flex flex-col py-3">
                <span className="font-medium">{L(s.title)}</span>
                <span className="text-xs text-muted-foreground">{L(s.tests)}</span>
              </li>
            ))}
          </ul>
        </SectionCard>
      )}

      {part === 'scenarios' && (
        <SectionCard
          title={t('Scenarios built in the portal', 'السيناريوهات المبنية في البوابة')}
          description={t('What the shopper plays out, for one channel. Same approval as the checklists.', 'ما يمثّله المتسوق لقناة واحدة. بنفس موافقة القوائم.')}
          actions={
            <Button
              size="sm"
              variant="outline"
              onClick={() =>
                setScenario({ id: newId('scx'), title: { en: '', ar: '' }, tests: { en: '', ar: '' }, channel: 'digital', status: 'draft', createdBy: me })
              }
            >
              <Plus aria-hidden />
              {t('New scenario', 'سيناريو جديد')}
            </Button>
          }
        >
          {st.scenarios.length === 0 ? (
            <p className="text-sm text-muted-foreground">{t('None yet.', 'لا شيء بعد.')}</p>
          ) : (
            <ul>
              {st.scenarios.map((s) => (
                <li key={s.id} className="row-divider flex flex-col gap-2 py-3 sm:flex-row sm:items-center sm:justify-between">
                  <span className="flex flex-col">
                    <span className="font-medium">{L(s.title)}</span>
                    <span className="text-xs text-muted-foreground">
                      {L(MS_CHANNEL_LABEL[s.channel])} · {L(s.tests)}
                    </span>
                  </span>
                  <span className="flex items-center gap-2">
                    <StatusBadge tone={TONE[s.status]}>{L(BUILDER_STATUS_LABEL[s.status])}</StatusBadge>
                    {isManager && s.status === 'pending' && (
                      <Button
                        size="sm"
                        onClick={() => {
                          saveScenario({ ...s, status: 'published', decidedBy: me })
                          log('action', { en: `Approved scenario "${s.title.en || s.title.ar}"`, ar: `وافق على السيناريو «${s.title.ar || s.title.en}»` })
                        }}
                      >
                        {t('Approve', 'موافقة')}
                      </Button>
                    )}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </SectionCard>
      )}

      {editing && <ChecklistBuilder initial={editing} isManager={isManager} onSave={onSave} onClose={() => setEditing(null)} />}

      {viewing && (
        <Dialog open onOpenChange={(o) => !o && setViewing(null)}>
          <DialogContent className="max-h-[90dvh] overflow-y-auto sm:max-w-2xl">
            <DialogTitle>{L(viewing.name)}</DialogTitle>
            <DialogDescription>
              {t(
                'Answer to try it: hidden questions appear when their condition is met, and the score updates.',
                'أجب لتجربتها: الأسئلة المخفية تظهر عند تحقق شرطها والدرجة تتحدث.',
              )}
            </DialogDescription>
            <DynamicForm checklist={viewing} answers={answers} onChange={setAnswers} />
          </DialogContent>
        </Dialog>
      )}

      {backing && (
        <Dialog open onOpenChange={(o) => !o && setBacking(null)}>
          <DialogContent className="sm:max-w-md">
            <DialogTitle>{t('Send back to the team', 'إعادة إلى الفريق')}</DialogTitle>
            <DialogDescription>{t('Say what to change. The writer sees it on the draft.', 'اكتب ما يجب تغييره. يراه كاتب المسودة عليها.')}</DialogDescription>
            <Textarea rows={3} value={note} onChange={(e) => setNote(e.target.value)} />
            <div className="flex justify-end gap-2">
              <Button variant="ghost" onClick={() => setBacking(null)}>
                {t('Cancel', 'إلغاء')}
              </Button>
              <Button
                disabled={!note.trim()}
                onClick={() => {
                  sendBackChecklist(backing.id, me, note.trim())
                  log('action', {
                    en: `Sent back checklist "${backing.name.en || backing.name.ar}": ${note.trim()}`,
                    ar: `أعاد القائمة «${backing.name.ar || backing.name.en}»: ${note.trim()}`,
                  })
                  setBacking(null)
                }}
              >
                {t('Send back', 'إعادة')}
              </Button>
            </div>
          </DialogContent>
        </Dialog>
      )}

      {scenario && (
        <Dialog open onOpenChange={(o) => !o && setScenario(null)}>
          <DialogContent className="sm:max-w-lg">
            <DialogTitle>{t('New scenario', 'سيناريو جديد')}</DialogTitle>
            <DialogDescription>{t('The situation the shopper plays and what it tests.', 'الموقف الذي يمثّله المتسوق وما الذي يختبره.')}</DialogDescription>
            <div className="flex flex-col gap-3">
              <Input
                placeholder={t('Title (English)', 'العنوان (بالإنجليزية)')}
                value={scenario.title.en}
                onChange={(e) => setScenario({ ...scenario, title: { ...scenario.title, en: e.target.value } })}
              />
              <Input
                dir="rtl"
                placeholder={t('Title (Arabic)', 'العنوان (بالعربية)')}
                value={scenario.title.ar}
                onChange={(e) => setScenario({ ...scenario, title: { ...scenario.title, ar: e.target.value } })}
              />
              <Textarea
                rows={2}
                placeholder={t('What it tests (English)', 'ما الذي يختبره (بالإنجليزية)')}
                value={scenario.tests.en}
                onChange={(e) => setScenario({ ...scenario, tests: { ...scenario.tests, en: e.target.value } })}
              />
              <Textarea
                dir="rtl"
                rows={2}
                placeholder={t('What it tests (Arabic)', 'ما الذي يختبره (بالعربية)')}
                value={scenario.tests.ar}
                onChange={(e) => setScenario({ ...scenario, tests: { ...scenario.tests, ar: e.target.value } })}
              />
              <Select value={scenario.channel} onValueChange={(v) => setScenario({ ...scenario, channel: v as MsChannel })}>
                <SelectTrigger className="h-9" aria-label={t('Channel', 'القناة')}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {(Object.keys(MS_CHANNEL_LABEL) as MsChannel[]).map((k) => (
                    <SelectItem key={k} value={k}>
                      {L(MS_CHANNEL_LABEL[k])}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
            <div className="flex justify-end gap-2">
              <Button variant="ghost" onClick={() => setScenario(null)}>
                {t('Cancel', 'إلغاء')}
              </Button>
              <Button
                disabled={!(scenario.title.en.trim() || scenario.title.ar.trim())}
                onClick={() => {
                  saveScenario({ ...scenario, status: isManager ? 'published' : 'pending', decidedBy: isManager ? me : undefined })
                  log('action', {
                    en: `${isManager ? 'Published' : 'Sent for approval'} scenario "${scenario.title.en || scenario.title.ar}"`,
                    ar: `${isManager ? 'نشر' : 'أرسل للموافقة'} السيناريو «${scenario.title.ar || scenario.title.en}»`,
                  })
                  setScenario(null)
                }}
              >
                {isManager ? t('Publish', 'نشر') : t('Send for approval', 'إرسال للموافقة')}
              </Button>
            </div>
          </DialogContent>
        </Dialog>
      )}
    </div>
  )
}
