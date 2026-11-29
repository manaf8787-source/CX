import { useMemo, useState } from 'react'
import { ArrowDown, ArrowUp, BarChart3, Eye, Plus, Rocket, Trash2 } from 'lucide-react'
import { useI18n } from '@/i18n'
import { useRole } from '@/auth/RoleContext'
import { useAuditActor } from '@/auth/useAuditActor'
import { ENVIRONMENTS } from '@/data/environments'
import { DEPARTMENTS, EMPLOYEES, departmentOf } from '@/data/hrPeople'
import { QUESTION_TYPE_LABEL, type MsQuestion, type QuestionType } from '@/data/msBuilder'
import {
  HR_CHANNEL_LABEL,
  SURVEY_STATUS_LABEL,
  audienceOf,
  canAnswer,
  saveHrSurvey,
  submitHrSurvey,
  useHrSurveys,
  validateSurvey,
  type HrChannel,
  type HrSurvey,
  type HrSurveyResponse,
} from '@/data/hrSurveys'
import { isVisible, type Answers } from '@/utils/msDynamic'
import type { EnvId } from '@/types'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { Switch } from '@/components/ui/switch'
import { Checkbox } from '@/components/ui/checkbox'
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/components/ui/sheet'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { KpiTile } from '@/components/common/KpiTile'
import { SectionCard } from '@/components/common/SectionCard'
import { StatusBadge } from '@/components/common/StatusBadge'
import { EmptyState } from '@/components/common/EmptyState'
import { DynamicForm } from '@/components/mysteryShopper/DynamicForm'
import { IN_CARD } from '@/pages/settings/SubPageHeader'

/**
 * Employee surveys (29 Nov, owner): the HR director builds and launches internal surveys to employees, sent through Odoo Links,
 * work email, WhatsApp, SMS or a QR code; one answer per registered employee. Super admin and Admin view only. Data: data/hrSurveys.ts.
 */
const TYPES: QuestionType[] = ['single', 'multi', 'dropdown', 'yesno', 'rating', 'text']
const CHANNELS: HrChannel[] = ['odoo_links', 'email', 'whatsapp', 'sms', 'qr']
const newId = (p: string) => `${p}-${Math.random().toString(36).slice(2, 8)}`

export function HrSurveysTab({ env }: { env: EnvId | 'all' }) {
  const { t, L } = useI18n()
  const { role } = useRole()
  const { log } = useAuditActor()
  const { surveys, responses } = useHrSurveys()
  const canEdit = role.id === 'hrmgr'
  const [editing, setEditing] = useState<HrSurvey | null>(null)
  const [results, setResults] = useState<string | null>(null)
  const [answering, setAnswering] = useState<string | null>(null)

  const blank = (): HrSurvey => ({
    id: newId('hs'),
    title: { en: '', ar: '' },
    intro: { en: '', ar: '' },
    status: 'draft',
    anonymous: true,
    minGroup: 5,
    questions: [],
    audience: { envs: env === 'all' ? [] : [env], departments: [], jobs: [], customerFacing: 'all', minTenureDays: 0 },
    channels: ['odoo_links'],
    opensOn: '2026-12-01',
    closesOn: '2026-12-15',
    remindDaysBefore: [3],
    createdBy: 'HR director',
    createdAt: new Date().toISOString().slice(0, 10),
  })

  const live = surveys.filter((s) => s.status === 'live')
  const stat = (s: HrSurvey) => {
    const people = audienceOf(s.audience).filter((e) => env === 'all' || e.envId === env)
    const got = responses.filter((r) => r.surveyId === s.id && people.some((p) => p.ref === r.employeeRef)).length
    return { people: people.length, got, rate: people.length ? Math.round((got / people.length) * 100) : 0 }
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="grid gap-3 sm:grid-cols-3">
        <KpiTile label={t('Live surveys', 'استبيانات قيد التشغيل')} value={live.length} />
        <KpiTile label={t('Answers this month', 'إجابات هذا الشهر')} value={responses.filter((r) => r.submittedAt >= '2026-11-01').length} />
        <KpiTile
          label={t('Response rate, live', 'نسبة الاستجابة، قيد التشغيل')}
          value={live.length ? Math.round(live.reduce((a, s) => a + stat(s).rate, 0) / live.length) : '—'}
          unit={live.length ? '%' : undefined}
        />
      </div>
      <SectionCard
        title={t('Employee surveys', 'استبيانات الموظفين')}
        description={t(
          'Internal surveys from HR to employees. Each registered employee answers once; a second answer is refused. Sent through Odoo Links, work email, WhatsApp, SMS or a QR code.',
          'استبيانات داخلية من الموارد البشرية للموظفين. كل موظف مسجّل يجيب مرة واحدة؛ والإجابة الثانية تُرفض. تُرسل عبر Odoo Links أو البريد الوظيفي أو واتساب أو SMS أو رمز QR.',
        )}
        actions={
          canEdit && (
            <Button size="sm" onClick={() => setEditing(blank())}>
              <Plus aria-hidden className="size-4" />
              {t('New survey', 'استبيان جديد')}
            </Button>
          )
        }
        contentClassName={IN_CARD}
      >
        {!canEdit && (
          <p className="text-muted-foreground mb-3 text-sm">
            {t('View only. The HR director creates and launches surveys.', 'للعرض فقط. مدير الموارد البشرية ينشئ الاستبيانات ويطلقها.')}
          </p>
        )}
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t('Survey', 'الاستبيان')}</TableHead>
              <TableHead>{t('Status', 'الحالة')}</TableHead>
              <TableHead>{t('Sent through', 'يُرسل عبر')}</TableHead>
              <TableHead>{t('Dates', 'التواريخ')}</TableHead>
              <TableHead className="text-end">{t('Answered', 'أجابوا')}</TableHead>
              <TableHead />
            </TableRow>
          </TableHeader>
          <TableBody>
            {surveys.map((s) => {
              const st = stat(s)
              return (
                <TableRow key={s.id}>
                  <TableCell>
                    <span className="font-medium">{L(s.title) || t('(untitled)', '(بلا عنوان)')}</span>
                    <div className="text-muted-foreground text-xs">
                      {t(`${s.questions.length} questions`, `${s.questions.length} أسئلة`)} ·{' '}
                      {s.anonymous ? t('anonymous', 'مجهول الهوية') : t('named', 'بالاسم')}
                    </div>
                  </TableCell>
                  <TableCell>
                    <StatusBadge tone={s.status === 'live' ? 'success' : s.status === 'draft' ? 'neutral' : 'info'}>
                      {L(SURVEY_STATUS_LABEL[s.status])}
                    </StatusBadge>
                  </TableCell>
                  <TableCell className="text-xs">{s.channels.map((c) => L(HR_CHANNEL_LABEL[c])).join(' · ')}</TableCell>
                  <TableCell className="text-xs tabular-nums">
                    {s.opensOn} → {s.closesOn}
                  </TableCell>
                  <TableCell className="text-end tabular-nums">{s.status === 'draft' ? '—' : `${st.got} / ${st.people} (${st.rate}%)`}</TableCell>
                  <TableCell>
                    <div className="flex justify-end gap-1">
                      {s.status !== 'draft' && (
                        <Button variant="ghost" size="sm" onClick={() => setResults(s.id)}>
                          <BarChart3 aria-hidden className="size-4" />
                          {t('Results', 'النتائج')}
                        </Button>
                      )}
                      {s.status === 'live' && (
                        <Button variant="ghost" size="sm" onClick={() => setAnswering(s.id)}>
                          <Eye aria-hidden className="size-4" />
                          {t('Answer as an employee', 'الإجابة كموظف')}
                        </Button>
                      )}
                      {canEdit && s.status === 'draft' && (
                        <Button variant="ghost" size="sm" onClick={() => setEditing(s)}>
                          {t('Edit', 'تعديل')}
                        </Button>
                      )}
                      {canEdit && s.status === 'live' && (
                        <Button
                          variant="ghost"
                          size="sm"
                          onClick={() => {
                            saveHrSurvey({ ...s, status: 'closed' })
                            log('hr_survey_closed', {
                              en: `Closed the employee survey "${s.title.en}"`,
                              ar: `أغلق استبيان الموظفين "${s.title.ar || s.title.en}"`,
                            })
                          }}
                        >
                          {t('Close', 'إغلاق')}
                        </Button>
                      )}
                    </div>
                  </TableCell>
                </TableRow>
              )
            })}
          </TableBody>
        </Table>
      </SectionCard>

      {editing && (
        <SurveyBuilder
          initial={editing}
          onClose={() => setEditing(null)}
          onSave={(s, launch) => {
            const today = '2026-11-29'
            const next: HrSurvey = launch ? { ...s, status: s.opensOn > today ? 'scheduled' : 'live', launchedAt: today } : s
            saveHrSurvey(next)
            log(launch ? 'hr_survey_launched' : 'action', {
              en: `${launch ? 'Launched' : 'Saved the draft of'} the employee survey "${s.title.en}" (${audienceOf(s.audience).length} employees, ${s.channels.join(', ')})`,
              ar: `${launch ? 'أطلق' : 'حفظ مسودة'} استبيان الموظفين "${s.title.ar || s.title.en}" (${audienceOf(s.audience).length} موظفاً)`,
            })
            setEditing(null)
          }}
        />
      )}
      <Sheet open={!!results} onOpenChange={(o) => !o && setResults(null)}>
        <SheetContent className="overflow-y-auto sm:max-w-[46rem]">
          {results && <SurveyResults survey={surveys.find((s) => s.id === results)!} responses={responses.filter((r) => r.surveyId === results)} env={env} />}
        </SheetContent>
      </Sheet>
      <Sheet open={!!answering} onOpenChange={(o) => !o && setAnswering(null)}>
        <SheetContent className="overflow-y-auto sm:max-w-[40rem]">
          {answering && <AnswerAsEmployee survey={surveys.find((s) => s.id === answering)!} responses={responses} />}
        </SheetContent>
      </Sheet>
    </div>
  )
}

// --- Builder ------------------------------------------------------------------------------------------------------------------

function SurveyBuilder({ initial, onClose, onSave }: { initial: HrSurvey; onClose: () => void; onSave: (s: HrSurvey, launch: boolean) => void }) {
  const { t, L } = useI18n()
  const [s, setS] = useState<HrSurvey>(initial)
  const [preview, setPreview] = useState<Answers>({})
  const issues = validateSurvey(s)
  const set = (p: Partial<HrSurvey>) => setS((x) => ({ ...x, ...p }))
  const setQ = (id: string, p: Partial<MsQuestion>) => setS((x) => ({ ...x, questions: x.questions.map((q) => (q.id === id ? { ...q, ...p } : q)) }))
  const addQ = (type: QuestionType) =>
    setS((x) => ({
      ...x,
      questions: [
        ...x.questions,
        {
          id: newId('q'),
          text: { en: '', ar: '' },
          type,
          weight: 0,
          critical: false,
          required: true,
          options: ['single', 'multi', 'dropdown'].includes(type)
            ? [
                { id: newId('o'), label: { en: 'Option 1', ar: 'خيار 1' }, score: 0 },
                { id: newId('o'), label: { en: 'Option 2', ar: 'خيار 2' }, score: 0 },
              ]
            : undefined,
        },
      ],
    }))
  const moveQ = (i: number, by: -1 | 1) =>
    setS((x) => {
      const qs = [...x.questions]
      const j = i + by
      if (j < 0 || j >= qs.length) return x
      ;[qs[i], qs[j]] = [qs[j], qs[i]]
      return { ...x, questions: qs }
    })
  const audienceSize = audienceOf(s.audience).length
  const toggle = <T,>(arr: T[], v: T, on: boolean) => (on ? [...arr, v] : arr.filter((x) => x !== v))
  const msg: Record<string, string> = {
    title: t('Give the survey a title.', 'أدخل عنواناً للاستبيان.'),
    questions: t('Add at least one question.', 'أضف سؤالاً واحداً على الأقل.'),
    question_text: t('Every question needs its text.', 'كل سؤال يحتاج نصه.'),
    options: t('Choice questions need at least two options.', 'أسئلة الاختيار تحتاج خيارين على الأقل.'),
    condition: t('A condition must point to an earlier question.', 'الشرط يجب أن يشير إلى سؤال سابق.'),
    channels: t('Pick at least one way to send it.', 'اختر طريقة إرسال واحدة على الأقل.'),
    dates: t('The closing date must be on or after the opening date.', 'تاريخ الإغلاق يجب أن يكون في يوم الفتح أو بعده.'),
    audience: t('Nobody matches the audience.', 'لا أحد يطابق الفئة المستهدفة.'),
    minGroup: t('Anonymous results need groups of at least 3.', 'النتائج المجهولة تحتاج مجموعات من 3 على الأقل.'),
  }

  return (
    <Sheet open onOpenChange={(o) => !o && onClose()}>
      <SheetContent className="overflow-y-auto sm:max-w-[56rem]">
        <SheetHeader>
          <SheetTitle>{initial.title.en ? t('Edit survey', 'تعديل الاستبيان') : t('New employee survey', 'استبيان موظفين جديد')}</SheetTitle>
          <SheetDescription>
            {t('Questions can show only after a given answer to an earlier one.', 'يمكن أن يظهر السؤال فقط بعد إجابة معيّنة على سؤال سابق.')}
          </SheetDescription>
        </SheetHeader>
        <div className="grid gap-6 px-4 pb-6 lg:grid-cols-[1fr_20rem]">
          <div className="flex flex-col gap-5">
            <section className="grid gap-3 sm:grid-cols-2">
              <label className="flex flex-col gap-1 text-sm">
                {t('Title (English)', 'العنوان (إنجليزي)')}
                <Input value={s.title.en} onChange={(e) => set({ title: { ...s.title, en: e.target.value } })} />
              </label>
              <label className="flex flex-col gap-1 text-sm">
                {t('Title (Arabic)', 'العنوان (عربي)')}
                <Input dir="rtl" value={s.title.ar} onChange={(e) => set({ title: { ...s.title, ar: e.target.value } })} />
              </label>
              <label className="flex flex-col gap-1 text-sm sm:col-span-2">
                {t('Introduction shown to employees', 'المقدمة التي يراها الموظف')}
                <Textarea rows={2} value={s.intro.en} onChange={(e) => set({ intro: { ...s.intro, en: e.target.value } })} />
              </label>
            </section>

            <section className="flex flex-col gap-3">
              <h3 className="text-sm font-medium">{t('Questions', 'الأسئلة')}</h3>
              {s.questions.map((q, i) => (
                <div key={q.id} className="card flex flex-col gap-2 p-3">
                  <div className="flex items-center gap-2">
                    <span className="text-muted-foreground w-6 tabular-nums">{i + 1}</span>
                    <span className="text-muted-foreground flex-1 text-xs">{L(QUESTION_TYPE_LABEL[q.type])}</span>
                    <label className="flex items-center gap-1.5 text-xs">
                      <Switch checked={q.required} onCheckedChange={(v) => setQ(q.id, { required: v })} />
                      {t('Required', 'إلزامي')}
                    </label>
                    <Button variant="ghost" size="icon" disabled={i === 0} aria-label={t('Move up', 'للأعلى')} onClick={() => moveQ(i, -1)}>
                      <ArrowUp aria-hidden className="size-4" />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon"
                      disabled={i === s.questions.length - 1}
                      aria-label={t('Move down', 'للأسفل')}
                      onClick={() => moveQ(i, 1)}
                    >
                      <ArrowDown aria-hidden className="size-4" />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon"
                      aria-label={t('Delete question', 'حذف السؤال')}
                      onClick={() =>
                        set({
                          questions: s.questions.filter((x) => x.id !== q.id).map((x) => (x.showIf?.questionId === q.id ? { ...x, showIf: undefined } : x)),
                        })
                      }
                    >
                      <Trash2 aria-hidden className="size-4" />
                    </Button>
                  </div>
                  <div className="grid gap-2 sm:grid-cols-2">
                    <Input
                      placeholder={t('Question (English)', 'السؤال (إنجليزي)')}
                      value={q.text.en}
                      onChange={(e) => setQ(q.id, { text: { ...q.text, en: e.target.value } })}
                    />
                    <Input
                      dir="rtl"
                      placeholder={t('Question (Arabic)', 'السؤال (عربي)')}
                      value={q.text.ar}
                      onChange={(e) => setQ(q.id, { text: { ...q.text, ar: e.target.value } })}
                    />
                  </div>
                  {q.options && (
                    <div className="flex flex-col gap-1.5 ps-6">
                      {q.options.map((o) => (
                        <div key={o.id} className="flex gap-2">
                          <Input
                            className="h-8"
                            value={o.label.en}
                            aria-label={t('Option', 'خيار')}
                            onChange={(e) =>
                              setQ(q.id, { options: q.options!.map((x) => (x.id === o.id ? { ...x, label: { ...x.label, en: e.target.value } } : x)) })
                            }
                          />
                          <Input
                            className="h-8"
                            dir="rtl"
                            value={o.label.ar}
                            aria-label={t('Option (Arabic)', 'خيار (عربي)')}
                            onChange={(e) =>
                              setQ(q.id, { options: q.options!.map((x) => (x.id === o.id ? { ...x, label: { ...x.label, ar: e.target.value } } : x)) })
                            }
                          />
                          <Button
                            variant="ghost"
                            size="icon"
                            aria-label={t('Remove option', 'حذف الخيار')}
                            onClick={() => setQ(q.id, { options: q.options!.filter((x) => x.id !== o.id) })}
                          >
                            <Trash2 aria-hidden className="size-4" />
                          </Button>
                        </div>
                      ))}
                      <Button
                        variant="ghost"
                        size="sm"
                        className="w-fit"
                        onClick={() =>
                          setQ(q.id, {
                            options: [
                              ...q.options!,
                              { id: newId('o'), label: { en: `Option ${q.options!.length + 1}`, ar: `خيار ${q.options!.length + 1}` }, score: 0 },
                            ],
                          })
                        }
                      >
                        <Plus aria-hidden className="size-4" />
                        {t('Add option', 'إضافة خيار')}
                      </Button>
                    </div>
                  )}
                  {i > 0 && (
                    <div className="flex flex-wrap items-center gap-2 ps-6 text-sm">
                      <span className="text-muted-foreground">{t('Show', 'يظهر')}</span>
                      <Select
                        value={q.showIf?.questionId ?? 'always'}
                        onValueChange={(v) => setQ(q.id, { showIf: v === 'always' ? undefined : { questionId: v, optionIds: [] } })}
                      >
                        <SelectTrigger className="h-8 min-w-48" aria-label={t('Condition', 'الشرط')}>
                          <SelectValue />
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="always">{t('always', 'دائماً')}</SelectItem>
                          {s.questions
                            .slice(0, i)
                            .filter((p) => p.options || p.type === 'yesno')
                            .map((p) => (
                              <SelectItem key={p.id} value={p.id}>
                                {t('when question', 'عندما السؤال')} {s.questions.indexOf(p) + 1} {t('is…', 'هو…')}
                              </SelectItem>
                            ))}
                        </SelectContent>
                      </Select>
                      {q.showIf &&
                        (() => {
                          const parent = s.questions.find((p) => p.id === q.showIf!.questionId)
                          const opts =
                            parent?.type === 'yesno'
                              ? [
                                  { id: 'yes', label: { en: 'Yes', ar: 'نعم' } },
                                  { id: 'no', label: { en: 'No', ar: 'لا' } },
                                ]
                              : (parent?.options ?? [])
                          return opts.map((o) => (
                            <label key={o.id} className="flex items-center gap-1.5">
                              <Checkbox
                                checked={q.showIf!.optionIds.includes(o.id)}
                                onCheckedChange={(v) => setQ(q.id, { showIf: { ...q.showIf!, optionIds: toggle(q.showIf!.optionIds, o.id, !!v) } })}
                              />
                              {L(o.label)}
                            </label>
                          ))
                        })()}
                    </div>
                  )}
                </div>
              ))}
              <div className="flex flex-wrap gap-2">
                {TYPES.map((ty) => (
                  <Button key={ty} variant="outline" size="sm" onClick={() => addQ(ty)}>
                    <Plus aria-hidden className="size-4" />
                    {L(QUESTION_TYPE_LABEL[ty])}
                  </Button>
                ))}
              </div>
            </section>

            <section className="flex flex-col gap-3">
              <h3 className="text-sm font-medium">{t(`Who gets it (${audienceSize} employees)`, `من يصله (${audienceSize} موظفاً)`)}</h3>
              <div className="flex flex-wrap gap-4 text-sm">
                {ENVIRONMENTS.map((e) => (
                  <label key={e.id} className="flex items-center gap-2">
                    <Checkbox
                      checked={s.audience.envs.includes(e.id)}
                      onCheckedChange={(v) => set({ audience: { ...s.audience, envs: toggle(s.audience.envs, e.id, !!v) } })}
                    />
                    {L(e.name)}
                  </label>
                ))}
              </div>
              <div className="flex flex-wrap gap-4 text-sm">
                {DEPARTMENTS.map((d) => (
                  <label key={d.id} className="flex items-center gap-2">
                    <Checkbox
                      checked={s.audience.departments.includes(d.id)}
                      onCheckedChange={(v) => set({ audience: { ...s.audience, departments: toggle(s.audience.departments, d.id, !!v) } })}
                    />
                    {L(d.name)}
                  </label>
                ))}
              </div>
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <Select
                  value={s.audience.customerFacing}
                  onValueChange={(v) => set({ audience: { ...s.audience, customerFacing: v as 'all' | 'yes' | 'no' } })}
                >
                  <SelectTrigger className="h-9 min-w-48" aria-label={t('Customer-facing', 'يتعامل مع العملاء')}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="all">{t('Customer-facing or not', 'مع العملاء أو لا')}</SelectItem>
                    <SelectItem value="yes">{t('Customer-facing only', 'مع العملاء فقط')}</SelectItem>
                    <SelectItem value="no">{t('Not customer-facing only', 'بلا تعامل مع العملاء فقط')}</SelectItem>
                  </SelectContent>
                </Select>
                <label className="flex items-center gap-2">
                  {t('Joined at least', 'انضم قبل')}
                  <Input
                    type="number"
                    className="h-9 w-20"
                    value={s.audience.minTenureDays}
                    onChange={(e) => set({ audience: { ...s.audience, minTenureDays: Number(e.target.value) } })}
                  />
                  {t('days ago', 'يوماً على الأقل')}
                </label>
              </div>
              <p className="text-muted-foreground text-xs">{t('No box ticked = everyone in that list.', 'بدون اختيار = الجميع في تلك القائمة.')}</p>
            </section>

            <section className="flex flex-col gap-3">
              <h3 className="text-sm font-medium">{t('How it is sent', 'طريقة الإرسال')}</h3>
              <div className="flex flex-wrap gap-4 text-sm">
                {CHANNELS.map((c) => (
                  <label key={c} className="flex items-center gap-2">
                    <Checkbox checked={s.channels.includes(c)} onCheckedChange={(v) => set({ channels: toggle(s.channels, c, !!v) })} />
                    {L(HR_CHANNEL_LABEL[c])}
                  </label>
                ))}
              </div>
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <label className="flex items-center gap-2">
                  {t('Opens', 'يفتح')}
                  <Input type="date" className="h-9 w-40" value={s.opensOn} onChange={(e) => set({ opensOn: e.target.value })} />
                </label>
                <label className="flex items-center gap-2">
                  {t('Closes', 'يغلق')}
                  <Input type="date" className="h-9 w-40" value={s.closesOn} onChange={(e) => set({ closesOn: e.target.value })} />
                </label>
                <label className="flex items-center gap-2">
                  {t('Reminders, days before closing', 'تذكيرات، أيام قبل الإغلاق')}
                  <Input
                    className="h-9 w-28"
                    value={s.remindDaysBefore.join(', ')}
                    onChange={(e) =>
                      set({
                        remindDaysBefore: e.target.value
                          .split(',')
                          .map((x) => Number(x.trim()))
                          .filter((n) => n > 0),
                      })
                    }
                  />
                </label>
              </div>
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <label className="flex items-center gap-2">
                  <Switch checked={s.anonymous} onCheckedChange={(v) => set({ anonymous: v })} />
                  {t('Anonymous results', 'نتائج مجهولة الهوية')}
                </label>
                {s.anonymous && (
                  <label className="flex items-center gap-2">
                    {t('Show results only for groups of at least', 'اعرض النتائج فقط لمجموعات من')}
                    <Input type="number" className="h-9 w-20" value={s.minGroup} onChange={(e) => set({ minGroup: Number(e.target.value) })} />
                  </label>
                )}
              </div>
              <p className="text-muted-foreground text-xs">
                {t(
                  'Either way each answer is tied to the employee so nobody answers twice; when anonymous, HR never sees who answered what.',
                  'في الحالتين كل إجابة مربوطة بالموظف حتى لا يجيب أحد مرتين؛ وعندما تكون مجهولة، لا ترى الموارد البشرية من أجاب بماذا.',
                )}
              </p>
            </section>

            {issues.length > 0 && (
              <ul role="alert" className="text-destructive list-disc ps-5 text-sm">
                {issues.map((i) => (
                  <li key={i}>{msg[i]}</li>
                ))}
              </ul>
            )}
            <div className="flex flex-wrap justify-end gap-2">
              <Button variant="outline" onClick={onClose}>
                {t('Cancel', 'إلغاء')}
              </Button>
              <Button variant="outline" disabled={!s.title.en.trim()} onClick={() => onSave(s, false)}>
                {t('Save draft', 'حفظ كمسودة')}
              </Button>
              <Button disabled={issues.length > 0} onClick={() => onSave(s, true)}>
                <Rocket aria-hidden className="size-4" />
                {t(`Launch to ${audienceSize}`, `إطلاق إلى ${audienceSize}`)}
              </Button>
            </div>
          </div>
          <aside className="flex flex-col gap-2">
            <h3 className="text-sm font-medium">{t('Preview', 'معاينة')}</h3>
            <div className="well p-3">
              {s.questions.length ? (
                <DynamicForm checklist={s} answers={preview} onChange={setPreview} showScore={false} />
              ) : (
                <p className="text-muted-foreground text-sm">{t('Add questions to preview.', 'أضف أسئلة للمعاينة.')}</p>
              )}
            </div>
          </aside>
        </div>
      </SheetContent>
    </Sheet>
  )
}

// --- Results ------------------------------------------------------------------------------------------------------------------

function SurveyResults({ survey, responses, env }: { survey: HrSurvey; responses: HrSurveyResponse[]; env: EnvId | 'all' }) {
  const { t, L } = useI18n()
  const people = audienceOf(survey.audience).filter((e) => env === 'all' || e.envId === env)
  const mine = responses.filter((r) => people.some((p) => p.ref === r.employeeRef))
  const byDept = useMemo(
    () =>
      [...new Set(people.map((p) => p.departmentId))].map((d) => {
        const inD = people.filter((p) => p.departmentId === d)
        const got = mine.filter((r) => inD.some((p) => p.ref === r.employeeRef)).length
        return { d, n: inD.length, got }
      }),
    [people, mine],
  )
  const small = survey.anonymous && mine.length < survey.minGroup
  const notYet = survey.anonymous ? [] : people.filter((p) => canAnswer(survey.id, p.ref, mine))
  return (
    <>
      <SheetHeader>
        <SheetTitle>{L(survey.title)}</SheetTitle>
        <SheetDescription>
          {t(`${mine.length} of ${people.length} answered`, `أجاب ${mine.length} من ${people.length}`)} · {L(SURVEY_STATUS_LABEL[survey.status])} ·{' '}
          {survey.anonymous ? t(`anonymous, groups of ${survey.minGroup}+`, `مجهول، مجموعات ${survey.minGroup}+`) : t('named', 'بالاسم')}
        </SheetDescription>
      </SheetHeader>
      <div className="flex flex-col gap-5 px-4 pb-6">
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-medium">{t('Response rate by department', 'نسبة الاستجابة حسب القسم')}</h3>
          <Table>
            <TableBody>
              {byDept.map(({ d, n, got }) => (
                <TableRow key={d}>
                  <TableCell>{L(departmentOf(d).name)}</TableCell>
                  <TableCell className="text-end tabular-nums">
                    {survey.anonymous && got < survey.minGroup
                      ? t(`fewer than ${survey.minGroup}`, `أقل من ${survey.minGroup}`)
                      : `${got} / ${n} (${Math.round((got / n) * 100)}%)`}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </section>
        {small ? (
          <EmptyState title={t(`Results show once ${survey.minGroup} people have answered`, `تظهر النتائج عندما يجيب ${survey.minGroup} أشخاص`)} />
        ) : (
          survey.questions.map((q, i) => {
            const ans = mine.map((r) => r.answers[q.id]).filter((a) => a !== undefined && a !== '' && !(Array.isArray(a) && !a.length))
            return (
              <section key={q.id} className="flex flex-col gap-1.5">
                <h3 className="text-sm font-medium">
                  {i + 1}. {L(q.text)} <span className="text-muted-foreground font-normal">({ans.length})</span>
                </h3>
                {q.type === 'rating' && (
                  <p className="text-sm">
                    {t('Average', 'المتوسط')}{' '}
                    <span className="tabular-nums">{ans.length ? (ans.reduce<number>((a, b) => a + Number(b), 0) / ans.length).toFixed(1) : '—'}</span> / 5
                  </p>
                )}
                {(q.type === 'yesno' || q.options) && (
                  <ul className="flex flex-col gap-1 text-sm">
                    {(q.type === 'yesno'
                      ? [
                          { id: 'yes', label: { en: 'Yes', ar: 'نعم' } },
                          { id: 'no', label: { en: 'No', ar: 'لا' } },
                        ]
                      : q.options!
                    ).map((o) => {
                      const n = ans.filter((a) => (Array.isArray(a) ? a.includes(o.id) : a === o.id)).length
                      const pct = ans.length ? Math.round((n / ans.length) * 100) : 0
                      return (
                        <li key={o.id} className="grid grid-cols-[12rem_1fr_3.5rem] items-center gap-2">
                          <span className="truncate">{L(o.label)}</span>
                          <span className="bg-muted h-2 rounded-full" aria-hidden>
                            <span className="bg-foreground block h-2 rounded-full" style={{ width: `${pct}%` }} />
                          </span>
                          <span className="text-end tabular-nums">{pct}%</span>
                        </li>
                      )
                    })}
                  </ul>
                )}
                {q.type === 'text' && (
                  <p className="text-muted-foreground text-xs">
                    {t('Text answers are read in the export (and classified in the backend).', 'الإجابات النصية تُقرأ في التصدير (وتُصنّف في الباك إند).')}
                  </p>
                )}
              </section>
            )
          })
        )}
        {!survey.anonymous && notYet.length > 0 && (
          <section className="flex flex-col gap-1">
            <h3 className="text-sm font-medium">{t(`Not answered yet (${notYet.length})`, `لم يجيبوا بعد (${notYet.length})`)}</h3>
            <p className="text-muted-foreground text-sm">
              {notYet
                .slice(0, 12)
                .map((p) => L(p.name))
                .join(' · ')}
              {notYet.length > 12 ? ' …' : ''}
            </p>
          </section>
        )}
      </div>
    </>
  )
}

// --- Answer as an employee (prototype of the employee's page) ------------------------------------------------------------------

function AnswerAsEmployee({ survey, responses }: { survey: HrSurvey; responses: HrSurveyResponse[] }) {
  const { t, L } = useI18n()
  const people = audienceOf(survey.audience)
  const [who, setWho] = useState(people[0]?.ref ?? '')
  const [answers, setAnswers] = useState<Answers>({})
  const [done, setDone] = useState<'ok' | 'twice' | null>(null)
  const already = !canAnswer(survey.id, who, responses)
  const missing = survey.questions.some((q) => q.required && isVisible(q, survey.questions, answers) && (answers[q.id] === undefined || answers[q.id] === ''))
  return (
    <>
      <SheetHeader>
        <SheetTitle>{L(survey.title)}</SheetTitle>
        <SheetDescription>{L(survey.intro)}</SheetDescription>
      </SheetHeader>
      <div className="flex flex-col gap-4 px-4 pb-6">
        <label className="flex flex-col gap-1 text-sm">
          {t('Signed in as (Odoo Links)', 'مسجّل الدخول باسم (Odoo Links)')}
          <Select
            value={who}
            onValueChange={(v) => {
              setWho(v)
              setDone(null)
              setAnswers({})
            }}
          >
            <SelectTrigger className="h-9" aria-label={t('Employee', 'الموظف')}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {people.slice(0, 40).map((p) => (
                <SelectItem key={p.ref} value={p.ref}>
                  {L(p.name)} · {p.ref}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </label>
        {done === 'ok' ? (
          <p role="status" className="text-sm">
            {t('Thank you. Your answer is recorded.', 'شكراً. تم تسجيل إجابتك.')}
          </p>
        ) : already || done === 'twice' ? (
          <p role="alert" className="text-sm">
            {t('You have already answered this survey. Each employee answers once.', 'لقد أجبت على هذا الاستبيان مسبقاً. كل موظف يجيب مرة واحدة.')}
          </p>
        ) : (
          <>
            <DynamicForm checklist={survey} answers={answers} onChange={setAnswers} showScore={false} />
            <Button
              disabled={missing}
              onClick={() =>
                setDone(
                  submitHrSurvey({ surveyId: survey.id, employeeRef: who, submittedAt: '2026-11-29', channel: survey.channels[0], answers }) ? 'ok' : 'twice',
                )
              }
            >
              {t('Submit', 'إرسال')}
            </Button>
          </>
        )}
        <p className="text-muted-foreground text-xs">
          {EMPLOYEES.length > 0 &&
            t(
              'Prototype of the employee page: in production the employee opens it from Odoo Links (signed in) or a personal link tied to their employee id.',
              'نموذج لصفحة الموظف: في التشغيل الفعلي يفتحها الموظف من Odoo Links (مسجّل الدخول) أو برابط شخصي مربوط برقمه الوظيفي.',
            )}
        </p>
      </div>
    </>
  )
}
