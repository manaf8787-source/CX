import { useState } from 'react'
import { ArrowDown, ArrowUp, Plus, Trash2 } from 'lucide-react'
import { useI18n } from '@/i18n'
import {
  HAS_OPTIONS,
  MS_CHANNEL_LABEL,
  QUESTION_TYPE_LABEL,
  SCORABLE,
  newId,
  type BuiltChecklist,
  type MsChannel,
  type MsQuestion,
  type QuestionType,
} from '@/data/msBuilder'
import { validateChecklist, type Answers } from '@/utils/msDynamic'
import { DynamicForm } from './DynamicForm'
import { StatusBadge } from '@/components/common/StatusBadge'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Checkbox } from '@/components/ui/checkbox'
import { Switch } from '@/components/ui/switch'
import { Dialog, DialogContent, DialogDescription, DialogTitle } from '@/components/ui/dialog'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import type { ProductId } from '@/types'
import { cn } from '@/lib/utils'

const blankQuestion = (): MsQuestion => ({
  id: newId('q'),
  text: { en: '', ar: '' },
  type: 'yesno',
  weight: 0,
  critical: false,
  required: true,
})
const blankOptions = () => [
  { id: newId('o'), label: { en: 'Yes, fully', ar: 'نعم، بالكامل' }, score: 100 },
  { id: newId('o'), label: { en: 'Partly', ar: 'جزئياً' }, score: 50 },
  { id: newId('o'), label: { en: 'No', ar: 'لا' }, score: 0 },
]

/**
 * The checklist builder (29 Nov, owner): name, product, channel, and questions of seven types with weights, critical flags, required
 * flags, conditions on an earlier answer and file attachments; a live preview on the right shows the form the shopper gets and its score.
 * Save as draft any time. The CX team submits for approval; the CX manager publishes. Nothing is checked until submit or publish.
 */
export function ChecklistBuilder({
  initial,
  isManager,
  onSave,
  onClose,
}: {
  initial: BuiltChecklist
  isManager: boolean
  onSave: (c: BuiltChecklist, action: 'draft' | 'submit' | 'publish') => void
  onClose: () => void
}) {
  const { t, L } = useI18n()
  const [c, setC] = useState<BuiltChecklist>(initial)
  const [preview, setPreview] = useState<Answers>({})
  const [tried, setTried] = useState(false)
  const problems = validateChecklist(c)
  const scoredTotal = c.questions.filter((q) => SCORABLE.includes(q.type) && q.weight > 0).reduce((s, q) => s + q.weight, 0)
  const setQ = (id: string, patch: Partial<MsQuestion>) => setC((x) => ({ ...x, questions: x.questions.map((q) => (q.id === id ? { ...q, ...patch } : q)) }))
  const move = (i: number, d: -1 | 1) =>
    setC((x) => {
      const qs = [...x.questions]
      const j = i + d
      if (j < 0 || j >= qs.length) return x
      ;[qs[i], qs[j]] = [qs[j], qs[i]]
      return { ...x, questions: qs }
    })
  const finish = (action: 'draft' | 'submit' | 'publish') => {
    if (action !== 'draft' && problems.length) return setTried(true)
    onSave(c, action)
  }

  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="max-h-[94dvh] overflow-y-auto sm:max-w-6xl">
        <DialogTitle>
          {initial.version > 1 ? t(`Edit checklist (version ${c.version})`, `تعديل القائمة (النسخة ${c.version})`) : t('Checklist builder', 'منشئ القوائم')}
        </DialogTitle>
        <DialogDescription>
          {t(
            'Questions, answers and scores. A question can show only after a given answer to an earlier one. The preview is the form the shopper gets.',
            'الأسئلة والإجابات والدرجات. يمكن أن يظهر السؤال فقط بعد إجابة محددة على سؤال سابق. المعاينة هي النموذج الذي يصل إلى المتسوق.',
          )}
        </DialogDescription>

        <div className="grid gap-6 lg:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
          <div className="flex flex-col gap-4">
            <div className="grid gap-3 sm:grid-cols-2">
              <label className="flex flex-col gap-1 text-sm">
                {t('Name (English)', 'الاسم (بالإنجليزية)')}
                <Input value={c.name.en} onChange={(e) => setC({ ...c, name: { ...c.name, en: e.target.value } })} />
              </label>
              <label className="flex flex-col gap-1 text-sm">
                {t('Name (Arabic)', 'الاسم (بالعربية)')}
                <Input dir="rtl" value={c.name.ar} onChange={(e) => setC({ ...c, name: { ...c.name, ar: e.target.value } })} />
              </label>
              <label className="flex flex-col gap-1 text-sm">
                {t('Product', 'المنتج')}
                <Select value={c.product} onValueChange={(v) => setC({ ...c, product: v as ProductId })}>
                  <SelectTrigger className="h-9">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="re">{t('PSI Real Estate', 'PSI العقارية')}</SelectItem>
                    <SelectItem value="af">{t('After-Sales', 'ما بعد البيع')}</SelectItem>
                  </SelectContent>
                </Select>
              </label>
              <label className="flex flex-col gap-1 text-sm">
                {t('Channel being tested', 'القناة التي يُختبر فيها')}
                <Select value={c.channel} onValueChange={(v) => setC({ ...c, channel: v as MsChannel })}>
                  <SelectTrigger className="h-9">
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
              </label>
            </div>

            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="label-style">{t(`Questions (${c.questions.length})`, `الأسئلة (${c.questions.length})`)}</h3>
              <StatusBadge tone={scoredTotal === 100 ? 'success' : 'warning'}>
                {t(`Weights ${scoredTotal}% of 100%`, `الأوزان ${scoredTotal}% من 100%`)}
              </StatusBadge>
            </div>

            <ol className="flex flex-col gap-3">
              {c.questions.map((q, i) => {
                const earlier = c.questions.slice(0, i).filter((p) => p.type === 'yesno' || HAS_OPTIONS.includes(p.type))
                const parent = q.showIf ? c.questions.find((p) => p.id === q.showIf!.questionId) : undefined
                const parentChoices = parent
                  ? parent.type === 'yesno'
                    ? [
                        { id: 'yes', label: { en: 'Yes', ar: 'نعم' } },
                        { id: 'no', label: { en: 'No', ar: 'لا' } },
                      ]
                    : (parent.options ?? [])
                  : []
                const bad = tried && problems.some((p) => p.questionId === q.id)
                return (
                  <li key={q.id} className={cn('flex flex-col gap-3 rounded-xl border p-3', bad ? 'border-(--status-error-text)' : 'border-line')}>
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-sm font-medium">{t(`Question ${i + 1}`, `السؤال ${i + 1}`)}</span>
                      <span className="flex gap-1">
                        <Button
                          type="button"
                          size="icon"
                          variant="ghost"
                          aria-label={t('Move up', 'تحريك لأعلى')}
                          onClick={() => move(i, -1)}
                          disabled={i === 0}
                        >
                          <ArrowUp />
                        </Button>
                        <Button
                          type="button"
                          size="icon"
                          variant="ghost"
                          aria-label={t('Move down', 'تحريك لأسفل')}
                          onClick={() => move(i, 1)}
                          disabled={i === c.questions.length - 1}
                        >
                          <ArrowDown />
                        </Button>
                        <Button
                          type="button"
                          size="icon"
                          variant="ghost"
                          aria-label={t('Delete question', 'حذف السؤال')}
                          onClick={() =>
                            setC((x) => ({
                              ...x,
                              questions: x.questions.filter((y) => y.id !== q.id).map((y) => (y.showIf?.questionId === q.id ? { ...y, showIf: undefined } : y)),
                            }))
                          }
                        >
                          <Trash2 />
                        </Button>
                      </span>
                    </div>
                    <div className="grid gap-2 sm:grid-cols-2">
                      <Input
                        placeholder={t('Question (English)', 'السؤال (بالإنجليزية)')}
                        value={q.text.en}
                        onChange={(e) => setQ(q.id, { text: { ...q.text, en: e.target.value } })}
                      />
                      <Input
                        dir="rtl"
                        placeholder={t('Question (Arabic)', 'السؤال (بالعربية)')}
                        value={q.text.ar}
                        onChange={(e) => setQ(q.id, { text: { ...q.text, ar: e.target.value } })}
                      />
                    </div>
                    <div className="flex flex-wrap items-center gap-3">
                      <Select
                        value={q.type}
                        onValueChange={(v) => {
                          const type = v as QuestionType
                          setQ(q.id, {
                            type,
                            options: HAS_OPTIONS.includes(type) ? (q.options?.length ? q.options : blankOptions()) : undefined,
                            weight: SCORABLE.includes(type) ? q.weight : 0,
                            critical: SCORABLE.includes(type) ? q.critical : false,
                            accept: type === 'file' ? ['photo', 'document'] : undefined,
                          })
                        }}
                      >
                        <SelectTrigger className="h-9 min-w-56" aria-label={t('Answer type', 'نوع الإجابة')}>
                          <SelectValue />
                        </SelectTrigger>
                        <SelectContent>
                          {(Object.keys(QUESTION_TYPE_LABEL) as QuestionType[]).map((k) => (
                            <SelectItem key={k} value={k}>
                              {L(QUESTION_TYPE_LABEL[k])}
                            </SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                      {SCORABLE.includes(q.type) && (
                        <label className="flex items-center gap-1.5 text-sm">
                          {t('Weight', 'الوزن')}
                          <Input
                            type="number"
                            min={0}
                            max={100}
                            className="h-9 w-20 text-end tabular"
                            value={q.weight}
                            onChange={(e) => setQ(q.id, { weight: Math.max(0, Number(e.target.value)) })}
                          />
                          %
                        </label>
                      )}
                      <label className="flex items-center gap-1.5 text-sm">
                        <Switch size="sm" checked={q.required} onCheckedChange={(v) => setQ(q.id, { required: v })} aria-label={t('Required', 'مطلوب')} />
                        {t('Required', 'مطلوب')}
                      </label>
                      {SCORABLE.includes(q.type) && (
                        <label className="flex items-center gap-1.5 text-sm">
                          <Switch size="sm" checked={q.critical} onCheckedChange={(v) => setQ(q.id, { critical: v })} aria-label={t('Critical', 'حرج')} />
                          {t('Critical', 'حرج')}
                        </label>
                      )}
                    </div>

                    {HAS_OPTIONS.includes(q.type) && (
                      <div className="flex flex-col gap-2">
                        <span className="text-xs text-muted-foreground">
                          {q.type === 'multi'
                            ? t(
                                'Answers and the share of the weight each earns (ticked answers add up, up to 100%).',
                                'الإجابات ونسبة الوزن لكل منها (الإجابات المختارة تُجمع حتى 100%).',
                              )
                            : t('Answers and the share of the weight each earns.', 'الإجابات ونسبة الوزن لكل منها.')}
                        </span>
                        {(q.options ?? []).map((o) => (
                          <div key={o.id} className="flex flex-wrap items-center gap-2">
                            <Input
                              className="h-8 min-w-40 flex-1"
                              placeholder={t('Answer (English)', 'الإجابة (بالإنجليزية)')}
                              value={o.label.en}
                              onChange={(e) =>
                                setQ(q.id, { options: q.options!.map((x) => (x.id === o.id ? { ...x, label: { ...x.label, en: e.target.value } } : x)) })
                              }
                            />
                            <Input
                              dir="rtl"
                              className="h-8 min-w-40 flex-1"
                              placeholder={t('Answer (Arabic)', 'الإجابة (بالعربية)')}
                              value={o.label.ar}
                              onChange={(e) =>
                                setQ(q.id, { options: q.options!.map((x) => (x.id === o.id ? { ...x, label: { ...x.label, ar: e.target.value } } : x)) })
                              }
                            />
                            <Input
                              type="number"
                              min={0}
                              max={100}
                              aria-label={t('Score', 'الدرجة')}
                              className="h-8 w-20 text-end tabular"
                              value={o.score}
                              onChange={(e) =>
                                setQ(q.id, {
                                  options: q.options!.map((x) => (x.id === o.id ? { ...x, score: Math.min(100, Math.max(0, Number(e.target.value))) } : x)),
                                })
                              }
                            />
                            <span className="text-xs text-muted-foreground">%</span>
                            {q.critical && (
                              <label className="flex items-center gap-1 text-xs">
                                <Checkbox
                                  checked={!!o.fails}
                                  onCheckedChange={(v) => setQ(q.id, { options: q.options!.map((x) => (x.id === o.id ? { ...x, fails: v === true } : x)) })}
                                />
                                {t('fails', 'فشل')}
                              </label>
                            )}
                            <Button
                              type="button"
                              size="icon"
                              variant="ghost"
                              aria-label={t('Remove answer', 'حذف الإجابة')}
                              onClick={() => setQ(q.id, { options: q.options!.filter((x) => x.id !== o.id) })}
                            >
                              <Trash2 />
                            </Button>
                          </div>
                        ))}
                        <Button
                          type="button"
                          size="sm"
                          variant="outline"
                          className="self-start"
                          onClick={() => setQ(q.id, { options: [...(q.options ?? []), { id: newId('o'), label: { en: '', ar: '' }, score: 0 }] })}
                        >
                          <Plus aria-hidden />
                          {t('Add an answer', 'أضف إجابة')}
                        </Button>
                      </div>
                    )}

                    {q.type === 'file' && (
                      <div className="flex flex-wrap items-center gap-3 text-sm">
                        {t('Accept', 'يقبل')}
                        {(['photo', 'document', 'audio'] as const).map((k) => (
                          <label key={k} className="flex items-center gap-1.5">
                            <Checkbox
                              checked={q.accept?.includes(k) ?? false}
                              onCheckedChange={(v) => setQ(q.id, { accept: v ? [...(q.accept ?? []), k] : (q.accept ?? []).filter((x) => x !== k) })}
                            />
                            {k === 'photo' ? t('Photo', 'صورة') : k === 'document' ? t('Document', 'مستند') : t('Recording', 'تسجيل')}
                          </label>
                        ))}
                      </div>
                    )}

                    {earlier.length > 0 && (
                      <div className="flex flex-wrap items-center gap-2 text-sm">
                        <span className="text-muted-foreground">{t('Show this question', 'أظهر هذا السؤال')}</span>
                        <Select
                          value={q.showIf?.questionId ?? 'always'}
                          onValueChange={(v) => setQ(q.id, { showIf: v === 'always' ? undefined : { questionId: v, optionIds: [] } })}
                        >
                          <SelectTrigger className="h-8 min-w-56" aria-label={t('Condition', 'الشرط')}>
                            <SelectValue />
                          </SelectTrigger>
                          <SelectContent>
                            <SelectItem value="always">{t('always', 'دائماً')}</SelectItem>
                            {earlier.map((p) => (
                              <SelectItem key={p.id} value={p.id}>
                                {t('when question', 'عندما يكون السؤال')} {c.questions.indexOf(p) + 1}: {L(p.text) || '…'}
                              </SelectItem>
                            ))}
                          </SelectContent>
                        </Select>
                        {parent && (
                          <>
                            <span className="text-muted-foreground">{t('is answered', 'إجابته')}</span>
                            {parentChoices.map((o) => (
                              <label key={o.id} className="flex items-center gap-1.5">
                                <Checkbox
                                  checked={q.showIf!.optionIds.includes(o.id)}
                                  onCheckedChange={(v) =>
                                    setQ(q.id, {
                                      showIf: {
                                        questionId: parent.id,
                                        optionIds: v ? [...q.showIf!.optionIds, o.id] : q.showIf!.optionIds.filter((x) => x !== o.id),
                                      },
                                    })
                                  }
                                />
                                {L(o.label) || '…'}
                              </label>
                            ))}
                          </>
                        )}
                      </div>
                    )}
                  </li>
                )
              })}
            </ol>
            <Button
              type="button"
              variant="outline"
              className="self-start"
              onClick={() => setC((x) => ({ ...x, questions: [...x.questions, blankQuestion()] }))}
            >
              <Plus aria-hidden />
              {t('Add a question', 'أضف سؤالاً')}
            </Button>

            {tried && problems.length > 0 && (
              <ul className="flex flex-col gap-1 rounded-xl bg-(--status-error-bg) p-3 text-sm">
                {problems.map((p, i) => (
                  <li key={i}>{L(p.message)}</li>
                ))}
              </ul>
            )}
          </div>

          <div className="flex flex-col gap-3 lg:sticky lg:top-0 lg:self-start">
            <h3 className="label-style">{t('Preview: what the shopper fills', 'معاينة: ما يعبّئه المتسوق')}</h3>
            <div className="max-h-[60dvh] overflow-y-auto rounded-2xl bg-well p-3">
              {c.questions.length ? (
                <DynamicForm checklist={c} answers={preview} onChange={setPreview} />
              ) : (
                <p className="text-sm text-muted-foreground">{t('Add a question to see it here.', 'أضف سؤالاً لتراه هنا.')}</p>
              )}
            </div>
            {Object.keys(preview).length > 0 && (
              <Button type="button" variant="ghost" size="sm" className="self-start" onClick={() => setPreview({})}>
                {t('Clear the preview answers', 'مسح إجابات المعاينة')}
              </Button>
            )}
          </div>
        </div>

        <div className="flex flex-wrap justify-end gap-2 border-t border-line pt-4">
          <Button variant="ghost" onClick={onClose}>
            {t('Cancel', 'إلغاء')}
          </Button>
          <Button variant="outline" onClick={() => finish('draft')}>
            {t('Save as draft', 'حفظ كمسودة')}
          </Button>
          {isManager ? (
            <Button onClick={() => finish('publish')}>{t('Publish', 'نشر')}</Button>
          ) : (
            <Button onClick={() => finish('submit')}>{t('Send for approval', 'إرسال للموافقة')}</Button>
          )}
        </div>
      </DialogContent>
    </Dialog>
  )
}
