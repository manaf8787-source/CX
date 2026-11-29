import { useState } from 'react'
import { useI18n } from '@/i18n'
import { useAuditActor } from '@/auth/useAuditActor'
import { useRulesConfig, useUpdateRuleConfig } from '@/services/queries'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { SectionCard } from '@/components/common/SectionCard'
import { LoadingState } from '@/components/common/LoadingState'
import { MOMENTS, productName, useContactPolicy } from '@/data/contactPolicy'

/**
 * The numbers that decide how often a customer is asked (they used to sit in Rules as configuration, decision 5). 29 Nov (owner):
 * the NPS and CSAT/CES caps moved to the survey contact rules (Admin > Survey contact rules, Super admin and Admin only), shown
 * here read-only; only "What stopped you?" stays editable by the CX manager. The old ids stay listed so Rules does not show them.
 */
export const SURVEY_RULE_IDS = ['rule_survey_nps_cap', 'rule_survey_csat_cap', 'rule_silence_why']
const EDITABLE_HERE = ['rule_silence_why']

const PLAIN: Record<string, { en: string; ar: string }> = {
  rule_survey_nps_cap: {
    en: 'The same customer is asked the NPS question at most once in this many days.',
    ar: 'العميل نفسه يُسأل سؤال NPS مرة واحدة كحد أقصى كل هذا العدد من الأيام.',
  },
  rule_survey_csat_cap: {
    en: 'The same customer is asked the satisfaction and effort questions at most once in this many days.',
    ar: 'العميل نفسه يُسأل أسئلة الرضا والجهد مرة واحدة كحد أقصى كل هذا العدد من الأيام.',
  },
  rule_silence_why: {
    en: 'After this many days of silence on an enquiry, we ask "What stopped you?".',
    ar: 'بعد هذا العدد من أيام الصمت على استفسار، نسأل «ما الذي أوقفك؟».',
  },
}

export function SurveyCaps({ canEdit }: { canEdit: boolean }) {
  const { t, L } = useI18n()
  const { log } = useAuditActor()
  const { data: rules, isLoading } = useRulesConfig()
  const update = useUpdateRuleConfig()
  const [draft, setDraft] = useState<Record<string, number>>({})
  const policy = useContactPolicy()
  const mine = EDITABLE_HERE.map((id) => (rules ?? []).find((r) => r.id === id)).filter((r) => !!r)

  return (
    <SectionCard
      title={t('How often we ask', 'كم مرة نسأل')}
      description={
        canEdit
          ? t(
              'The numbers you can change. A change applies to the surveys sent from now on.',
              'الأرقام التي يمكنك تغييرها. التغيير يسري على الاستبيانات المرسلة من الآن.',
            )
          : t('View only. The CX manager changes these.', 'للعرض فقط. يغيّرها مدير تجربة العملاء.')
      }
    >
      <div className="well mb-4 flex flex-col gap-2 p-3 text-sm" data-testid="contact-policy-summary">
        <p className="t-ui-strong">{t('Contact rules (set by the Super admin and the Admin)', 'قواعد التواصل (يضبطها المشرف العام والمشرف)')}</p>
        <p>
          {t(
            `At most ${policy.maxInvites} survey invitations per person in ${policy.windowDays} days across all products, at least ${policy.minGapDays} days apart. PSI brand NPS once in ${policy.brandNpsDays} days.`,
            `بحد أقصى ${policy.maxInvites} دعوات استبيان للشخص خلال ${policy.windowDays} يوماً على كل المنتجات، وبين كل دعوتين ${policy.minGapDays} أيام على الأقل. NPS عن PSI مرة كل ${policy.brandNpsDays} يوماً.`,
          )}
        </p>
        <p className="text-muted-foreground">
          {policy.products
            .map(
              (r) =>
                `${L(productName(r.product))}: CSAT/CES ${r.csatCesDays}${t('d', 'ي')}, NPS ${r.npsDays}${t('d', 'ي')}${r.samplePct < 100 ? `, ${t('sample', 'عينة')} ${r.samplePct}%` : ''}`,
            )
            .join(' · ')}
        </p>
        <p className="text-muted-foreground">
          {t('Priority: ', 'الأولوية: ')}
          {policy.priorities
            .slice(0, 5)
            .map((m, i) => `${i + 1}. ${L(MOMENTS[m].name)}`)
            .join(' · ')}
          {' …'}
        </p>
      </div>
      {isLoading ? (
        <LoadingState rows={3} />
      ) : (
        <ul className="flex flex-col" data-testid="survey-caps">
          {mine.map((r) => {
            const dirty = draft[r.id] !== undefined && draft[r.id] !== r.value
            return (
              <li key={r.id} className="row-divider flex flex-col gap-2 py-3.5 first:pt-0 last:pb-0 sm:flex-row sm:items-center sm:justify-between sm:gap-6">
                <div className="flex min-w-0 flex-col gap-0.5">
                  <label htmlFor={`cap-${r.id}`} className="t-ui-strong">
                    {L(r.label)}
                  </label>
                  <span className="t-caption">{PLAIN[r.id] ? L(PLAIN[r.id]) : ''}</span>
                </div>
                <div className="flex shrink-0 items-center gap-2">
                  {canEdit ? (
                    <>
                      <Input
                        id={`cap-${r.id}`}
                        type="number"
                        inputMode="numeric"
                        min={1}
                        className="h-9 w-24 text-end tabular"
                        value={draft[r.id] ?? r.value}
                        onChange={(e) => setDraft((d) => ({ ...d, [r.id]: Number(e.target.value) }))}
                      />
                      <span className="w-12 text-sm text-muted-foreground">{L(r.unit)}</span>
                      <Button
                        size="sm"
                        className={dirty ? '' : 'invisible'}
                        aria-hidden={!dirty}
                        tabIndex={dirty ? 0 : -1}
                        disabled={!(draft[r.id] >= 1)}
                        onClick={() => {
                          update.mutate({ id: r.id, value: draft[r.id] })
                          log('action', {
                            en: `Changed "${r.label.en}" from ${r.value} to ${draft[r.id]} ${r.unit.en}`,
                            ar: `غيّر "${r.label.ar}" من ${r.value} إلى ${draft[r.id]} ${r.unit.ar}`,
                          })
                          setDraft((d) => {
                            const { [r.id]: _gone, ...rest } = d
                            return rest
                          })
                        }}
                      >
                        {t('Save', 'حفظ')}
                      </Button>
                    </>
                  ) : (
                    <span className="t-ui-strong tabular">
                      {r.value} <span className="font-normal text-muted-foreground">{L(r.unit)}</span>
                    </span>
                  )}
                </div>
              </li>
            )
          })}
        </ul>
      )}
    </SectionCard>
  )
}
