import { useState } from 'react'
import { ArrowDown, ArrowUp, RotateCcw } from 'lucide-react'
import { useI18n } from '@/i18n'
import { useRole } from '@/auth/RoleContext'
import { useAuditActor } from '@/auth/useAuditActor'
import { apiEnabled } from '@/api/config'
import {
  DEFAULT_POLICY,
  MOMENTS,
  POLICY_PRODUCTS,
  productName,
  saveContactPolicy,
  useContactPolicy,
  validatePolicy,
  type ContactPolicy,
  type ProductRule,
} from '@/data/contactPolicy'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { PageHeader } from '@/components/common/PageHeader'
import { SectionCard } from '@/components/common/SectionCard'
import { IN_CARD } from '@/pages/settings/SubPageHeader'

/**
 * Survey contact rules (29 Nov, owner): the Super admin and the Admin set how often one person may be asked across every PSI
 * product, the cap per product, sampling, exemptions, and the priority order when two surveys compete. The CX side reads them in
 * the Surveys hub. Every save is audited with what changed. Logic: utils/contactPolicy.ts.
 */
export default function ContactPolicyPage() {
  const { t, L } = useI18n()
  const { role } = useRole()
  const { log } = useAuditActor()
  const saved = useContactPolicy()
  const canEdit = role.id === 'admin' || role.id === 'useradmin'
  const [draft, setDraft] = useState<ContactPolicy>(saved)
  const issues = validatePolicy(draft)
  const dirty = JSON.stringify(draft) !== JSON.stringify(saved)
  const set = (p: Partial<ContactPolicy>) => setDraft((d) => ({ ...d, ...p }))
  const setProduct = (id: ProductRule['product'], p: Partial<ProductRule>) =>
    setDraft((d) => ({ ...d, products: d.products.map((r) => (r.product === id ? { ...r, ...p } : r)) }))
  const move = (i: number, by: -1 | 1) =>
    setDraft((d) => {
      const pr = [...d.priorities]
      const j = i + by
      if (j < 0 || j >= pr.length) return d
      ;[pr[i], pr[j]] = [pr[j], pr[i]]
      return { ...d, priorities: pr }
    })

  const changes = () => {
    const out: string[] = []
    const keys: (keyof ContactPolicy)[] = [
      'maxInvites',
      'windowDays',
      'minGapDays',
      'brandNpsDays',
      'queueDays',
      'lateEventHours',
      'exemptReminders',
      'exemptInApp',
      'recoveryAlwaysOnce',
    ]
    for (const k of keys) if (draft[k] !== saved[k]) out.push(`${k}: ${String(saved[k])} → ${String(draft[k])}`)
    for (const r of draft.products) {
      const o = saved.products.find((x) => x.product === r.product)
      if (o && (o.csatCesDays !== r.csatCesDays || o.npsDays !== r.npsDays || o.samplePct !== r.samplePct))
        out.push(`${r.product}: CSAT/CES ${r.csatCesDays}d, NPS ${r.npsDays}d, sample ${r.samplePct}%`)
    }
    if (draft.priorities.join() !== saved.priorities.join()) out.push(`priorities: ${draft.priorities.join(' > ')}`)
    return out.join('; ')
  }

  const num = (value: number, onChange: (n: number) => void, label: string, invalid?: boolean) =>
    canEdit ? (
      <Input
        type="number"
        inputMode="numeric"
        aria-label={label}
        aria-invalid={invalid || undefined}
        className="h-9 w-24 text-end tabular-nums"
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
      />
    ) : (
      <span className="tabular-nums">{value}</span>
    )

  const row = (label: string, hint: string, control: React.ReactNode) => (
    <li className="row-divider flex flex-col gap-2 py-3.5 first:pt-0 last:pb-0 sm:flex-row sm:items-center sm:justify-between sm:gap-6">
      <div className="flex min-w-0 flex-col gap-0.5">
        <span className="t-ui-strong">{label}</span>
        <span className="t-caption">{hint}</span>
      </div>
      <div className="flex shrink-0 items-center gap-2">{control}</div>
    </li>
  )

  return (
    <div data-density="comfortable" className="flex flex-col gap-5">
      <PageHeader
        title={t('Survey contact rules', 'قواعد التواصل للاستبيانات')}
        description={t(
          'How often one person may be asked, across every PSI product. A customer who uses several products can be asked by each of them, within a global cap. Super admin and Admin only; the CX team sees these rules in the Surveys hub.',
          'كم مرة يُسأل الشخص نفسه، على كل منتجات PSI. العميل الذي يستخدم أكثر من منتج يمكن أن يسأله كل منتج، ضمن حد عام. للمشرف العام والمشرف فقط؛ وفريق تجربة العملاء يرى هذه القواعد في مركز الاستبيانات.',
        )}
        actions={
          canEdit && (
            <div className="flex gap-2">
              <Button variant="ghost" size="sm" onClick={() => setDraft(DEFAULT_POLICY)}>
                <RotateCcw aria-hidden className="size-4" />
                {t('Back to defaults', 'الرجوع للافتراضي')}
              </Button>
              <Button variant="outline" size="sm" disabled={!dirty} onClick={() => setDraft(saved)}>
                {t('Cancel', 'إلغاء')}
              </Button>
              <Button
                size="sm"
                disabled={!dirty || issues.length > 0}
                onClick={() => {
                  const what = changes()
                  saveContactPolicy({ ...draft, updatedAt: new Date().toISOString() })
                  // 29 Nov: with the backend on, the server writes this audit line itself, with the diff
                  if (!apiEnabled) log('contact_policy_changed', { en: `Survey contact rules: ${what}`, ar: `قواعد التواصل للاستبيانات: ${what}` })
                }}
              >
                {t('Save', 'حفظ')}
              </Button>
            </div>
          )
        }
      />
      {issues.length > 0 && (
        <p role="alert" className="text-destructive text-sm">
          {t(
            'Some values are out of range (marked). Gap ≤ window; window 7–365 days; NPS per product 30–365 days; sample 1–100%.',
            'بعض القيم خارج النطاق (معلّمة). المسافة ≤ النافذة؛ النافذة 7–365 يوماً؛ NPS لكل منتج 30–365 يوماً؛ العينة 1–100%.',
          )}
        </p>
      )}

      <SectionCard title={t('1 · Global cap per person (all products)', '1 · الحد العام للشخص (كل المنتجات)')}>
        <ul className="flex flex-col">
          {row(
            t('Invitations at most', 'عدد الدعوات كحد أقصى'),
            t('Survey invitations one person can get from all products together.', 'دعوات الاستبيان التي يمكن أن يتلقاها الشخص من كل المنتجات معاً.'),
            <>
              {num(draft.maxInvites, (n) => set({ maxInvites: n }), t('Invitations at most', 'عدد الدعوات كحد أقصى'), issues.includes('maxInvites'))}
              <span className="text-muted-foreground text-sm">{t('in', 'خلال')}</span>
              {num(draft.windowDays, (n) => set({ windowDays: n }), t('Window, days', 'النافذة، أيام'), issues.includes('windowDays'))}
              <span className="text-muted-foreground text-sm">{t('days', 'يوماً')}</span>
            </>,
          )}
          {row(
            t('Minimum gap', 'أقل مسافة'),
            t('Days between any two invitations to the same person.', 'أيام بين أي دعوتين للشخص نفسه.'),
            <>
              {num(draft.minGapDays, (n) => set({ minGapDays: n }), t('Minimum gap, days', 'أقل مسافة، أيام'), issues.includes('minGapDays'))}
              <span className="text-muted-foreground text-sm">{t('days', 'يوماً')}</span>
            </>,
          )}
          {row(
            t('PSI brand NPS', 'NPS عن PSI كشركة'),
            t('The relationship NPS about PSI as a company, at most once in.', 'NPS العلاقة عن PSI كشركة، مرة واحدة كحد أقصى خلال.'),
            <>
              {num(draft.brandNpsDays, (n) => set({ brandNpsDays: n }), t('Brand NPS, days', 'NPS الشركة، أيام'), issues.includes('brandNpsDays'))}
              <span className="text-muted-foreground text-sm">{t('days', 'يوماً')}</span>
            </>,
          )}
        </ul>
      </SectionCard>

      <SectionCard
        title={t('2 · Per product', '2 · لكل منتج')}
        description={t(
          'Each product can ask the same person once per period for each instrument. Sampling: the share of eligible moments that get a survey (use it for high-volume products).',
          'كل منتج يمكنه سؤال الشخص نفسه مرة في كل فترة لكل نوع استبيان. العينة: نسبة اللحظات المؤهلة التي يُرسل لها استبيان (للمنتجات ذات الحجم الكبير).',
        )}
        contentClassName={IN_CARD}
      >
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t('Product', 'المنتج')}</TableHead>
              <TableHead className="text-end">{t('CSAT / CES once in (days)', 'CSAT / CES مرة كل (أيام)')}</TableHead>
              <TableHead className="text-end">{t('NPS once in (days)', 'NPS مرة كل (أيام)')}</TableHead>
              <TableHead className="text-end">{t('Sample %', 'العينة %')}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {POLICY_PRODUCTS.map((pp) => {
              const r = draft.products.find((x) => x.product === pp.id)!
              const bad = issues.includes(`product:${pp.id}`)
              return (
                <TableRow key={pp.id}>
                  <TableCell>{L(productName(pp.id))}</TableCell>
                  <TableCell className="text-end">
                    <div className="flex justify-end">
                      {num(r.csatCesDays, (n) => setProduct(pp.id, { csatCesDays: n }), t('CSAT / CES days', 'أيام CSAT / CES'), bad)}
                    </div>
                  </TableCell>
                  <TableCell className="text-end">
                    <div className="flex justify-end">{num(r.npsDays, (n) => setProduct(pp.id, { npsDays: n }), t('NPS days', 'أيام NPS'), bad)}</div>
                  </TableCell>
                  <TableCell className="text-end">
                    <div className="flex justify-end">{num(r.samplePct, (n) => setProduct(pp.id, { samplePct: n }), t('Sample %', 'العينة %'), bad)}</div>
                  </TableCell>
                </TableRow>
              )
            })}
          </TableBody>
        </Table>
      </SectionCard>

      <SectionCard
        title={t('3 · Priority when two surveys compete', '3 · الأولوية عند تعارض استبيانين')}
        description={t(
          'When the caps allow only one survey, the highest in this list goes. The others wait for a free slot, then are dropped.',
          'عندما تسمح الحدود باستبيان واحد فقط، يُرسل الأعلى في هذه القائمة. والباقي ينتظر مكاناً متاحاً، ثم يُلغى.',
        )}
      >
        <ol className="flex flex-col">
          {draft.priorities.map((m, i) => (
            <li key={m} className="row-divider flex items-center gap-3 py-2.5 first:pt-0 last:pb-0">
              <span className="text-muted-foreground w-6 text-end tabular-nums">{i + 1}</span>
              <div className="flex min-w-0 flex-1 flex-col">
                <span className="t-ui-strong">{L(MOMENTS[m].name)}</span>
                <span className="t-caption">{L(MOMENTS[m].example)}</span>
              </div>
              {canEdit && (
                <div className="flex gap-1">
                  <Button
                    variant="ghost"
                    size="icon"
                    disabled={i === 0}
                    aria-label={t(`Move "${MOMENTS[m].name.en}" up`, `نقل "${MOMENTS[m].name.ar}" للأعلى`)}
                    onClick={() => move(i, -1)}
                  >
                    <ArrowUp aria-hidden className="size-4" />
                  </Button>
                  <Button
                    variant="ghost"
                    size="icon"
                    disabled={i === draft.priorities.length - 1}
                    aria-label={t(`Move "${MOMENTS[m].name.en}" down`, `نقل "${MOMENTS[m].name.ar}" للأسفل`)}
                    onClick={() => move(i, 1)}
                  >
                    <ArrowDown aria-hidden className="size-4" />
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ol>
      </SectionCard>

      <SectionCard title={t('4 · Exemptions, waiting and late events', '4 · الاستثناءات والانتظار والأحداث المتأخرة')}>
        <ul className="flex flex-col">
          {row(
            t('Reminders do not count', 'التذكيرات لا تُحسب'),
            t('A reminder of a survey already sent is not a new invitation.', 'تذكير باستبيان أُرسل سابقاً ليس دعوة جديدة.'),
            <Switch
              checked={draft.exemptReminders}
              disabled={!canEdit}
              onCheckedChange={(v) => set({ exemptReminders: v })}
              aria-label={t('Reminders do not count', 'التذكيرات لا تُحسب')}
            />,
          )}
          {row(
            t('One-tap in-app ratings do not count', 'التقييمات اللحظية داخل التطبيق لا تُحسب'),
            t(
              'For example, rating each stop during a tour. They are part of the moment, not an invitation.',
              'مثلاً تقييم كل محطة أثناء الجولة. هي جزء من اللحظة، وليست دعوة.',
            ),
            <Switch
              checked={draft.exemptInApp}
              disabled={!canEdit}
              onCheckedChange={(v) => set({ exemptInApp: v })}
              aria-label={t('In-app ratings do not count', 'التقييمات داخل التطبيق لا تُحسب')}
            />,
          )}
          {row(
            t('Re-survey after a closed complaint always goes once', 'إعادة الاستبيان بعد إغلاق شكوى تُرسل دائماً مرة واحدة'),
            t('Even when the caps are reached: it checks that the fix worked.', 'حتى لو اكتملت الحدود: هي للتحقق من نجاح الحل.'),
            <Switch
              checked={draft.recoveryAlwaysOnce}
              disabled={!canEdit}
              onCheckedChange={(v) => set({ recoveryAlwaysOnce: v })}
              aria-label={t('Re-survey always once', 'إعادة الاستبيان دائماً مرة')}
            />,
          )}
          {row(
            t('A waiting survey is dropped after', 'الاستبيان المنتظر يُلغى بعد'),
            t('A survey that lost to a higher priority waits this long for a free slot.', 'الاستبيان الذي خسر أمام أولوية أعلى ينتظر هذه المدة لمكان متاح.'),
            <>
              {num(draft.queueDays, (n) => set({ queueDays: n }), t('Queue days', 'أيام الانتظار'), issues.includes('queueDays'))}
              <span className="text-muted-foreground text-sm">{t('days', 'يوماً')}</span>
            </>,
          )}
          {row(
            t('Late events still surveyed within', 'الأحداث المتأخرة تُستبين خلال'),
            t(
              'After an outage, events sent again still get their survey if the moment was this recent; older ones are dropped.',
              'بعد أي توقف، الأحداث المعاد إرسالها تحصل على استبيانها إذا كانت اللحظة بهذا القرب؛ والأقدم تُلغى.',
            ),
            <>
              {num(draft.lateEventHours, (n) => set({ lateEventHours: n }), t('Late event hours', 'ساعات الأحداث المتأخرة'), issues.includes('lateEventHours'))}
              <span className="text-muted-foreground text-sm">{t('hours', 'ساعة')}</span>
            </>,
          )}
        </ul>
      </SectionCard>
      {saved.updatedAt && (
        <p className="text-muted-foreground text-xs">
          {t('Last saved', 'آخر حفظ')} {new Date(saved.updatedAt).toLocaleString('en-GB', { timeZone: 'Asia/Dubai' })}
        </p>
      )}
    </div>
  )
}
