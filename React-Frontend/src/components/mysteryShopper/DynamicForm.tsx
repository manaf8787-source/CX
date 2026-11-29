import { Paperclip } from 'lucide-react'
import { useI18n } from '@/i18n'
import type { BuiltChecklist, MsQuestion } from '@/data/msBuilder'
import { isVisible, scoreDynamic, type Answers } from '@/utils/msDynamic'
import { StatusBadge } from '@/components/common/StatusBadge'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { Checkbox } from '@/components/ui/checkbox'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { cn } from '@/lib/utils'

/**
 * A built checklist as the shopper fills it (the portal page the WhatsApp or SMS link opens, and the preview in the builder). Questions
 * with a condition appear only after the answer that shows them; the score updates as answers come in. Files are named only in the
 * prototype (nothing is uploaded).
 */
export function DynamicForm({
  checklist,
  answers,
  onChange,
  showScore = true,
}: {
  checklist: Pick<BuiltChecklist, 'questions'>
  answers: Answers
  onChange: (next: Answers) => void
  showScore?: boolean
}) {
  const { t, L } = useI18n()
  const s = scoreDynamic(checklist, answers)
  const visible = checklist.questions.filter((q) => isVisible(q, checklist.questions, answers))
  const set = (id: string, v: Answers[string]) => onChange({ ...answers, [id]: v })

  return (
    <div className="flex flex-col gap-4">
      {showScore && (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <StatusBadge tone={s.score == null ? 'neutral' : s.score >= 80 ? 'success' : s.score >= 60 ? 'warning' : 'danger'}>
            {t('Score', 'الدرجة')} {s.score == null ? '–' : `${s.score}%`}
          </StatusBadge>
          {s.criticalFails > 0 && <StatusBadge tone="danger">{t(`${s.criticalFails} critical failed`, `${s.criticalFails} حرج فشل`)}</StatusBadge>}
          {s.missing.length > 0 && <span className="text-muted-foreground">{t(`${s.missing.length} required left`, `${s.missing.length} مطلوب متبقٍ`)}</span>}
        </div>
      )}
      <ol className="flex flex-col gap-3">
        {visible.map((q) => (
          <li key={q.id} className={cn('flex flex-col gap-2 rounded-xl border border-line p-3', q.showIf && 'ms-4 border-dashed')}>
            <span className="flex flex-wrap items-start gap-2 text-sm font-medium text-foreground">
              <span className="min-w-0 flex-1">
                {L(q.text)}
                {q.required && <span className="ms-1 text-(--status-error-text)">*</span>}
              </span>
              {q.critical && <StatusBadge tone="danger">{t('critical', 'حرج')}</StatusBadge>}
            </span>
            <QuestionInput q={q} value={answers[q.id]} onChange={(v) => set(q.id, v)} />
          </li>
        ))}
      </ol>
    </div>
  )
}

function QuestionInput({ q, value, onChange }: { q: MsQuestion; value: Answers[string]; onChange: (v: Answers[string]) => void }) {
  const { t, L } = useI18n()
  const opts = q.options ?? []
  if (q.type === 'yesno' || q.type === 'single') {
    const choices =
      q.type === 'yesno'
        ? [
            { id: 'yes', label: { en: 'Yes', ar: 'نعم' } },
            { id: 'no', label: { en: 'No', ar: 'لا' } },
          ]
        : opts
    return (
      <div role="radiogroup" className="flex flex-wrap gap-2">
        {choices.map((o) => (
          <button
            key={o.id}
            type="button"
            role="radio"
            aria-checked={value === o.id}
            onClick={() => onChange(o.id)}
            className={cn(
              'rounded-full border px-3 py-1.5 text-sm',
              value === o.id ? 'material-dark border-transparent' : 'border-line bg-well hover:bg-well-hover',
            )}
          >
            {L(o.label)}
          </button>
        ))}
      </div>
    )
  }
  if (q.type === 'dropdown')
    return (
      <Select value={typeof value === 'string' ? value : ''} onValueChange={onChange}>
        <SelectTrigger className="h-9 w-full sm:w-72" aria-label={L(q.text)}>
          <SelectValue placeholder={t('Choose…', 'اختر…')} />
        </SelectTrigger>
        <SelectContent>
          {opts.map((o) => (
            <SelectItem key={o.id} value={o.id}>
              {L(o.label)}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    )
  if (q.type === 'multi') {
    const picked = Array.isArray(value) ? value : []
    return (
      <div className="flex flex-col gap-1.5">
        {opts.map((o) => (
          <label key={o.id} className="flex items-center gap-2 text-sm">
            <Checkbox checked={picked.includes(o.id)} onCheckedChange={(v) => onChange(v ? [...picked, o.id] : picked.filter((x) => x !== o.id))} />
            {L(o.label)}
          </label>
        ))}
      </div>
    )
  }
  if (q.type === 'rating')
    return (
      <div className="flex gap-1.5" role="radiogroup">
        {[1, 2, 3, 4, 5].map((n) => (
          <button
            key={n}
            type="button"
            role="radio"
            aria-checked={value === n}
            onClick={() => onChange(n)}
            className={cn(
              'size-9 rounded-full border text-sm tabular',
              value === n ? 'material-dark border-transparent' : 'border-line bg-well hover:bg-well-hover',
            )}
          >
            {n}
          </button>
        ))}
      </div>
    )
  if (q.type === 'text') return <Textarea rows={2} value={typeof value === 'string' ? value : ''} onChange={(e) => onChange(e.target.value)} />
  // file: the prototype keeps the names only
  const files = Array.isArray(value) ? value : []
  return (
    <div className="flex flex-col gap-1.5">
      <label className="inline-flex w-fit cursor-pointer items-center gap-2 rounded-full border border-line px-3 py-1.5 text-sm hover:bg-well">
        <Paperclip aria-hidden className="size-4" />
        {t('Attach', 'إرفاق')} {q.accept?.length ? `(${q.accept.join(', ')})` : ''}
        <Input type="file" multiple className="sr-only" onChange={(e) => onChange([...files, ...Array.from(e.target.files ?? []).map((f) => f.name)])} />
      </label>
      {files.length > 0 && <span className="text-xs text-muted-foreground">{files.join(' · ')}</span>}
    </div>
  )
}
