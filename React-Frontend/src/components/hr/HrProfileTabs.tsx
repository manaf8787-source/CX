import { useMemo, useState } from 'react'
import { ChevronRight, ExternalLink, SlidersHorizontal } from 'lucide-react'
import { Link } from 'react-router-dom'
import { useAuditActor } from '@/auth/useAuditActor'
import { Input } from '@/components/ui/input'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { useI18n } from '@/i18n'
import { ENVIRONMENTS } from '@/data/environments'
import { CONTRACT_LABEL, DEPARTMENTS, EMPLOYEES, KPIS, KPI_SCORES, KPI_SOURCE_LABEL, PERIODS, departmentOf, employeeOf, jobOf } from '@/data/hrPeople'
import {
  APPRAISALS,
  APPRAISAL_STATUS_LABEL,
  CYCLES,
  ENV_MOVES,
  LIFECYCLE_CASES,
  ODOO_MODELS,
  OWNER_LABEL,
  PROFILE_NOW,
  RATING_LABEL,
  SKILLS,
  SKILL_LEVELS,
  STEPS,
  type AppraisalStatus,
  type LifecycleKind,
} from '@/data/hrProfile'
import {
  DEFAULT_THRESHOLDS,
  PERSONAS,
  PERSONA_DETAIL,
  PERSONA_ORDER,
  SIGNALS_EXPLAINED,
  personaOf,
  personaRule,
  savePersonaThresholds,
  signalsFor,
  usePersonaThresholds,
  validateThresholds,
  type PersonaId,
  type PersonaThresholds,
} from '@/utils/employeePersona'
import type { EnvId } from '@/types'
import { Button } from '@/components/ui/button'
import { Segmented } from '@/components/ui/segmented'
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/components/ui/sheet'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { KpiTile } from '@/components/common/KpiTile'
import { SectionCard } from '@/components/common/SectionCard'
import { StatusBadge } from '@/components/common/StatusBadge'
import { EmptyState } from '@/components/common/EmptyState'
import { RankedBars } from '@/components/common/charts'
import { IN_CARD } from '@/pages/settings/SubPageHeader'

/**
 * HR performance, the second set of Odoo tabs (29 Nov, owner): Appraisals, Onboarding and exit, Personas, Odoo connection, and the
 * employee profile panel (opened from Employees and Personas). HR director, Super admin and Admin only; every view follows the
 * environment chosen on the page. Backend: HR-Odoo-Performance-and-SLA-Backend-Spec.md (sections 6 to 10).
 */
type Env = EnvId | 'all'
const ALL = 'all'
const envName = (id: EnvId) => ENVIRONMENTS.find((e) => e.id === id)?.name ?? { en: id, ar: id }
const inEnv = (env: Env, e: EnvId) => env === ALL || e === env
const DAY = 86_400_000

/** Persona per active employee, computed once. */
export function usePersonas() {
  const th = usePersonaThresholds()
  return useMemo(() => {
    const out = new Map<string, { id: PersonaId; signals: ReturnType<typeof signalsFor> }>()
    for (const e of EMPLOYEES) {
      if (!e.active) continue
      const signals = signalsFor(e, KPIS, KPI_SCORES, SKILL_LEVELS, SKILLS)
      out.set(e.ref, { id: personaOf(signals, th), signals })
    }
    return out
  }, [th])
}

// --- Employee profile ----------------------------------------------------------------------------------------------------------

export function EmployeeProfile({ employeeRef, onClose, onOpen }: { employeeRef: string | null; onClose: () => void; onOpen?: (ref: string) => void }) {
  const { t, L } = useI18n()
  const personas = usePersonas()
  const e = EMPLOYEES.find((x) => x.ref === employeeRef)
  const p = e ? personas.get(e.ref) : undefined
  const manager = employeeOf(e?.managerRef)
  const reports = e ? EMPLOYEES.filter((x) => x.managerRef === e.ref && x.active).length : 0
  const years = e ? Math.max(0, Math.floor((PROFILE_NOW - Date.parse(e.joinedOn)) / (365.25 * DAY))) : 0
  return (
    <Sheet open={!!e} onOpenChange={(o) => !o && onClose()}>
      <SheetContent className="overflow-y-auto sm:max-w-[44rem]">
        {e && (
          <>
            <SheetHeader>
              <SheetTitle>
                {L(e.name)} · {L(jobOf(e.jobId).name)}
              </SheetTitle>
              <SheetDescription>
                {e.ref} · {L(envName(e.envId))} · {L(departmentOf(e.departmentId).division)} · {L(departmentOf(e.departmentId).name)}
                {!e.active && ` · ${t('departed', 'غادر')}`}
              </SheetDescription>
            </SheetHeader>
            <div className="flex flex-col gap-5 px-4 pb-6">
              <section className="flex flex-col gap-2">
                <h3 className="text-sm font-medium">{t('Employee details (Odoo)', 'بيانات الموظف (Odoo)')}</h3>
                <dl className="grid grid-cols-1 gap-x-6 gap-y-2 text-sm sm:grid-cols-2">
                  {(
                    [
                      [t('Employee number', 'الرقم الوظيفي'), <span className="font-mono">{e.ref}</span>],
                      [t('Work email', 'البريد الوظيفي'), e.email],
                      [t('Mobile', 'الجوال'), <span dir="ltr">{e.phone}</span>],
                      [t('Office', 'المكتب'), L(e.location)],
                      [
                        t('Direct manager', 'المدير المباشر'),
                        manager ? (
                          <button type="button" className="text-primary text-start hover:underline" onClick={() => onOpen?.(manager.ref)}>
                            {L(manager.name)} · {manager.ref}
                          </button>
                        ) : (
                          t('Heads the team', 'يرأس الفريق')
                        ),
                      ],
                      [t('Team size', 'حجم الفريق'), reports ? t(`${reports} direct reports`, `${reports} موظفين تحت إدارته`) : '—'],
                      [t('Grade', 'الدرجة'), e.grade],
                      [t('Contract', 'العقد'), L(CONTRACT_LABEL[e.contractType])],
                      [t('Joined', 'تاريخ المباشرة'), `${e.joinedOn.slice(0, 7)} · ${t(`${years} years`, `${years} سنوات`)}`],
                      [t('Customer-facing', 'يتعامل مع العملاء'), e.customerFacing ? t('Yes', 'نعم') : t('No', 'لا')],
                      [t('Languages', 'اللغات'), e.languages.join(', ')],
                    ] as [string, React.ReactNode][]
                  ).map(([k, v]) => (
                    <div key={k} className="flex flex-col">
                      <dt className="text-muted-foreground text-xs">{k}</dt>
                      <dd>{v}</dd>
                    </div>
                  ))}
                </dl>
              </section>
              {p && (
                <div className="well flex flex-col gap-1 p-3">
                  <div className="flex flex-wrap items-center gap-2">
                    <StatusBadge tone={PERSONAS[p.id].tone}>{L(PERSONAS[p.id].name)}</StatusBadge>
                    <span className="text-muted-foreground text-xs">
                      {t('Results', 'النتائج')} {p.signals.results === null ? '—' : `${Math.round(p.signals.results)}%`} ·{' '}
                      {t('Skills vs target', 'المهارات مقابل المستهدف')} {p.signals.skills === null ? '—' : `${Math.round(p.signals.skills)}%`} ·{' '}
                      {t('Trend', 'الاتجاه')} {p.signals.trend === null ? '—' : `${p.signals.trend > 0 ? '+' : ''}${p.signals.trend}`}
                    </span>
                  </div>
                  <p className="text-sm">{L(PERSONAS[p.id].action)}</p>
                </div>
              )}

              <section className="flex flex-col gap-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h3 className="text-sm font-medium">{t('Scorecard by month', 'بطاقة الأداء شهرياً')}</h3>
                  {e.crmUserId && (
                    <Link to="/agents/sales" className="text-primary inline-flex items-center gap-1 text-xs font-medium hover:underline">
                      {t('Same numbers in the Sales agents report', 'نفس الأرقام في تقرير وكلاء المبيعات')}
                      <ExternalLink aria-hidden className="size-3.5" />
                    </Link>
                  )}
                </div>
                {KPIS.some((k) => k.jobId === e.jobId && k.source === 'crm') && !e.crmUserId && (
                  <p className="text-muted-foreground text-xs">
                    {t('Not linked to a CRM user yet, so the CRM KPIs are empty.', 'غير مربوط بمستخدم في CRM بعد، لذلك مؤشرات CRM فارغة.')}
                  </p>
                )}
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>{t('KPI', 'المؤشر')}</TableHead>
                      <TableHead>{t('Source', 'المصدر')}</TableHead>
                      <TableHead className="text-end">{t('Weight', 'الوزن')}</TableHead>
                      {PERIODS.map((pr) => (
                        <TableHead key={pr} className="text-end">
                          {pr}
                        </TableHead>
                      ))}
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {KPIS.filter((k) => k.jobId === e.jobId).map((k) => (
                      <TableRow key={k.id}>
                        <TableCell>{L(k.name)}</TableCell>
                        <TableCell className="text-muted-foreground text-xs">{L(KPI_SOURCE_LABEL[k.source])}</TableCell>
                        <TableCell className="text-end tabular-nums">{k.weight}%</TableCell>
                        {PERIODS.map((pr) => {
                          const s = KPI_SCORES.find((x) => x.employeeRef === e.ref && x.kpiId === k.id && x.period === pr)
                          return (
                            <TableCell key={pr} className="text-end tabular-nums">
                              {s ? (
                                <span className={s.score < 80 ? 'text-destructive' : ''}>
                                  {s.actual} {k.unit}
                                </span>
                              ) : k.source === 'not_recorded' ? (
                                <span className="text-muted-foreground text-xs">{t('not recorded', 'غير مسجّل')}</span>
                              ) : (
                                '—'
                              )}
                            </TableCell>
                          )
                        })}
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </section>

              <section className="flex flex-col gap-2">
                <h3 className="text-sm font-medium">{t('Skills against the job target', 'المهارات مقابل مستوى الوظيفة')}</h3>
                <ul className="flex flex-col gap-2">
                  {SKILL_LEVELS.filter((l) => l.employeeRef === e.ref).map((l) => {
                    const sk = SKILLS.find((s) => s.id === l.skillId)!
                    const tgt = sk.target[e.jobId]
                    return (
                      <li key={l.skillId} className="grid grid-cols-[10rem_1fr_auto] items-center gap-3 text-sm">
                        <span>{L(sk.name)}</span>
                        <span className="bg-muted relative h-2 rounded-full" aria-hidden>
                          <span
                            className={`absolute inset-y-0 start-0 rounded-full ${l.level >= tgt ? 'bg-[var(--success)]' : 'bg-[var(--warning)]'}`}
                            style={{ width: `${(l.level / 5) * 100}%` }}
                          />
                          <span className="bg-foreground absolute inset-y-[-3px] w-0.5" style={{ insetInlineStart: `${(tgt / 5) * 100}%` }} />
                        </span>
                        <span className="tabular-nums">
                          {l.level} / {t(`target ${tgt}`, `المستهدف ${tgt}`)}
                        </span>
                      </li>
                    )
                  })}
                </ul>
              </section>

              <section className="flex flex-col gap-2">
                <h3 className="text-sm font-medium">{t('Appraisals', 'التقييمات')}</h3>
                <ul className="flex flex-col gap-1 text-sm">
                  {APPRAISALS.filter((a) => a.employeeRef === e.ref).map((a) => (
                    <li key={a.cycleId} className="flex flex-wrap items-center gap-2">
                      <span className="w-40">{L(CYCLES.find((c) => c.id === a.cycleId)!.name)}</span>
                      <StatusBadge tone={a.status === 'done' ? 'success' : 'neutral'}>{L(APPRAISAL_STATUS_LABEL[a.status])}</StatusBadge>
                      {a.rating && (
                        <span>
                          {a.rating}/5 · {L(RATING_LABEL[a.rating])}
                        </span>
                      )}
                    </li>
                  ))}
                </ul>
              </section>

              <section className="flex flex-col gap-2">
                <h3 className="text-sm font-medium">{t('Training completed', 'التدريب المكتمل')}</h3>
                {e.trainings.length === 0 ? (
                  <p className="text-muted-foreground text-sm">{t('No training recorded this year.', 'لا تدريب مسجّل هذا العام.')}</p>
                ) : (
                  <ul className="flex flex-col gap-1 text-sm">
                    {e.trainings.map((tr) => (
                      <li key={tr.name.en} className="flex justify-between gap-3">
                        <span>{L(tr.name)}</span>
                        <span className="text-muted-foreground tabular-nums">{tr.on}</span>
                      </li>
                    ))}
                  </ul>
                )}
              </section>

              {e.recognitions.length > 0 && (
                <section className="flex flex-col gap-2">
                  <h3 className="text-sm font-medium">{t('Recognition', 'التقدير')}</h3>
                  <ul className="flex flex-col gap-1 text-sm">
                    {e.recognitions.map((r) => (
                      <li key={r.name.en + r.on} className="flex justify-between gap-3">
                        <span>{L(r.name)}</span>
                        <span className="text-muted-foreground tabular-nums">{r.on}</span>
                      </li>
                    ))}
                  </ul>
                </section>
              )}

              <section className="flex flex-col gap-2">
                <h3 className="text-sm font-medium">{t('Environment history', 'تاريخ البيئات')}</h3>
                {ENV_MOVES.filter((m) => m.employeeRef === e.ref).length === 0 ? (
                  <p className="text-muted-foreground text-sm">
                    {t('Always in', 'دائماً في')} {L(envName(e.envId))}
                  </p>
                ) : (
                  ENV_MOVES.filter((m) => m.employeeRef === e.ref).map((m) => (
                    <p key={m.on} className="text-sm">
                      {L(envName(m.from))} → {L(envName(m.to))} · {m.on}
                    </p>
                  ))
                )}
                <p className="text-muted-foreground text-xs">
                  {t('Each result counts in the environment the employee was in that month.', 'كل نتيجة تُحسب في البيئة التي كان فيها الموظف في ذلك الشهر.')}
                </p>
              </section>
            </div>
          </>
        )}
      </SheetContent>
    </Sheet>
  )
}

// --- Appraisals ----------------------------------------------------------------------------------------------------------------

export function AppraisalsTab({ env, onOpen }: { env: Env; onOpen: (ref: string) => void }) {
  const { t, L } = useI18n()
  const [cycle, setCycle] = useState(CYCLES[CYCLES.length - 1].id)
  const c = CYCLES.find((x) => x.id === cycle)!
  const rows = APPRAISALS.filter((a) => a.cycleId === cycle && inEnv(env, a.envId))
  const count = (s: AppraisalStatus) => rows.filter((a) => a.status === s).length
  const late = Date.parse(c.deadline) < PROFILE_NOW ? rows.filter((a) => a.status !== 'done').length : 0
  const daysLeft = Math.ceil((Date.parse(c.deadline) - PROFILE_NOW) / DAY)
  const ratings = [1, 2, 3, 4, 5].map((r) => ({ key: String(r), label: `${r} · ${L(RATING_LABEL[r])}`, value: rows.filter((a) => a.rating === r).length }))
  const byDept = DEPARTMENTS.map((d) => {
    const mine = rows.filter((a) => EMPLOYEES.find((e) => e.ref === a.employeeRef)?.departmentId === d.id)
    return { d, total: mine.length, done: mine.filter((a) => a.status === 'done').length }
  }).filter((x) => x.total)
  const pending = rows.filter((a) => a.status !== 'done')
  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center gap-2">
        <Select value={cycle} onValueChange={setCycle}>
          <SelectTrigger aria-label={t('Appraisal cycle', 'دورة التقييم')} className="h-9 min-w-48">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {CYCLES.map((x) => (
              <SelectItem key={x.id} value={x.id}>
                {L(x.name)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <span className="text-muted-foreground text-sm">
          {t('Deadline', 'الموعد النهائي')} {c.deadline}
          {daysLeft > 0 ? t(` · ${daysLeft} days left`, ` · باقي ${daysLeft} يوماً`) : ''}
        </span>
      </div>
      <div className="grid gap-3 sm:grid-cols-4">
        <KpiTile
          label={t('Done', 'مكتمل')}
          value={count('done')}
          sub={rows.length ? `${Math.round((count('done') / rows.length) * 100)}%` : undefined}
          accent="var(--success)"
        />
        <KpiTile label={t('With the manager', 'لدى المدير')} value={count('manager_review')} />
        <KpiTile label={t('Self review', 'التقييم الذاتي')} value={count('self_review')} />
        <KpiTile
          label={late ? t('Late (deadline passed)', 'متأخر (انتهى الموعد)') : t('Not started', 'لم يبدأ')}
          value={late || count('not_started')}
          accent={late ? 'var(--destructive)' : undefined}
        />
      </div>
      <div className="grid gap-4 lg:grid-cols-2">
        <SectionCard
          title={t('Ratings', 'التقديرات')}
          description={t('Appraisals done in this cycle, on the Odoo 1 to 5 scale.', 'التقييمات المكتملة في هذه الدورة، على مقياس Odoo من 1 إلى 5.')}
        >
          {ratings.every((r) => !r.value) ? (
            <EmptyState title={t('No appraisal done yet', 'لا تقييم مكتمل بعد')} />
          ) : (
            <RankedBars items={ratings} label={t('Ratings', 'التقديرات')} labelWidth="minmax(6rem,13rem)" />
          )}
        </SectionCard>
        <SectionCard title={t('Progress by department', 'التقدّم حسب القسم')} contentClassName={IN_CARD}>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t('Department', 'القسم')}</TableHead>
                <TableHead className="text-end">{t('Done', 'مكتمل')}</TableHead>
                <TableHead className="text-end">%</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {byDept.map(({ d, total, done }) => (
                <TableRow key={d.id}>
                  <TableCell>{L(d.name)}</TableCell>
                  <TableCell className="text-end tabular-nums">
                    {done} / {total}
                  </TableCell>
                  <TableCell className="text-end tabular-nums">{Math.round((done / total) * 100)}%</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </SectionCard>
      </div>
      <SectionCard title={t(`Still open (${pending.length})`, `ما زالت مفتوحة (${pending.length})`)} contentClassName={IN_CARD}>
        {pending.length === 0 ? (
          <EmptyState title={t('Every appraisal is done', 'كل التقييمات مكتملة')} />
        ) : (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t('Employee', 'الموظف')}</TableHead>
                <TableHead>{t('Environment', 'البيئة')}</TableHead>
                <TableHead>{t('Job position', 'المسمى الوظيفي')}</TableHead>
                <TableHead>{t('Manager', 'المدير')}</TableHead>
                <TableHead>{t('Status', 'الحالة')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {pending.slice(0, 40).map((a) => {
                const e = EMPLOYEES.find((x) => x.ref === a.employeeRef)!
                return (
                  <TableRow key={a.employeeRef}>
                    <TableCell className="font-mono text-xs">
                      <button type="button" className="text-primary hover:underline" onClick={() => onOpen(a.employeeRef)}>
                        {a.employeeRef}
                      </button>
                    </TableCell>
                    <TableCell>{L(envName(a.envId))}</TableCell>
                    <TableCell>{L(jobOf(e.jobId).name)}</TableCell>
                    <TableCell className="font-mono text-xs">{a.managerRef}</TableCell>
                    <TableCell>
                      <StatusBadge tone={a.status === 'not_started' ? 'warning' : 'neutral'}>{L(APPRAISAL_STATUS_LABEL[a.status])}</StatusBadge>
                    </TableCell>
                  </TableRow>
                )
              })}
            </TableBody>
          </Table>
        )}
      </SectionCard>
    </div>
  )
}

// --- Onboarding and exit -------------------------------------------------------------------------------------------------------

export function LifecycleTab({ env }: { env: Env }) {
  const { t, L } = useI18n()
  const [kind, setKind] = useState<LifecycleKind>('onboarding')
  const steps = STEPS[kind]
  const cases = LIFECYCLE_CASES.filter((c) => c.kind === kind && inEnv(env, c.envId)).sort((a, b) => a.keyDate.localeCompare(b.keyDate))
  const open = cases.filter((c) => steps.some((s) => !c.done[s.id]))
  const impact = steps.filter((s) => s.customerImpact)
  const keyPassed = (c: (typeof cases)[number]) => Date.parse(c.keyDate) <= PROFILE_NOW
  const impactMissing = open.filter((c) => keyPassed(c) && impact.some((s) => !c.done[s.id])).length
  return (
    <div className="flex flex-col gap-4">
      <Segmented<LifecycleKind>
        label={t('Onboarding or exit', 'تهيئة أو إنهاء خدمة')}
        variant="pressed"
        value={kind}
        onValueChange={setKind}
        options={[
          { value: 'onboarding', label: t('Onboarding', 'التهيئة') },
          { value: 'exit', label: t('Exit', 'إنهاء الخدمة') },
        ]}
      />
      <div className="grid gap-3 sm:grid-cols-3">
        <KpiTile label={t('Open cases', 'حالات مفتوحة')} value={open.length} />
        <KpiTile label={t('Completed', 'مكتملة')} value={cases.length - open.length} accent="var(--success)" />
        <KpiTile
          label={
            kind === 'onboarding'
              ? t('Started without accounts or training', 'باشر دون حسابات أو تدريب')
              : t('Left with access or customers not handed over', 'غادر دون إلغاء الصلاحيات أو تسليم العملاء')
          }
          value={impactMissing}
          accent={impactMissing ? 'var(--destructive)' : undefined}
          sub={t('Steps that touch customers', 'خطوات تمس العملاء')}
        />
      </div>
      <SectionCard
        title={kind === 'onboarding' ? t('Onboarding cases', 'حالات التهيئة') : t('Exit cases', 'حالات إنهاء الخدمة')}
        description={t(
          'Each step comes from the Odoo activity plan. Steps that touch customers are marked; the SLAs for them are set in the SLAs and KPIs settings tab.',
          'كل خطوة من خطة الأنشطة في Odoo. الخطوات التي تمس العملاء معلّمة؛ واتفاقيات الخدمة الخاصة بها تُضبط في تاب إعدادات SLAs والمؤشرات.',
        )}
        contentClassName={IN_CARD}
      >
        {cases.length === 0 ? (
          <EmptyState title={t('No cases in this environment', 'لا حالات في هذه البيئة')} />
        ) : (
          <div className="overflow-x-auto">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t('Case', 'الحالة')}</TableHead>
                  <TableHead>{t('Environment', 'البيئة')}</TableHead>
                  <TableHead>{kind === 'onboarding' ? t('Joining day', 'يوم المباشرة') : t('Last day', 'آخر يوم')}</TableHead>
                  {steps.map((s) => (
                    <TableHead key={s.id} className="min-w-28 text-xs">
                      {L(s.label)}
                      <div className="text-muted-foreground font-normal">
                        {L(OWNER_LABEL[s.owner])}
                        {s.customerImpact ? ` · ${t('customers', 'العملاء')}` : ''}
                      </div>
                    </TableHead>
                  ))}
                </TableRow>
              </TableHeader>
              <TableBody>
                {cases.map((c) => (
                  <TableRow key={c.id}>
                    <TableCell className="font-mono text-xs">
                      {c.id}
                      <div className="text-muted-foreground font-sans">{L(jobOf(c.jobId).name)}</div>
                    </TableCell>
                    <TableCell>{L(envName(c.envId))}</TableCell>
                    <TableCell className="tabular-nums">{c.keyDate}</TableCell>
                    {steps.map((s) => (
                      <TableCell key={s.id}>
                        {c.done[s.id] ? (
                          <StatusBadge tone="success">{c.done[s.id].slice(5)}</StatusBadge>
                        ) : s.customerImpact && keyPassed(c) ? (
                          <StatusBadge tone="danger">{t('Missing', 'ناقص')}</StatusBadge>
                        ) : (
                          <span className="text-muted-foreground text-xs">{t('Open', 'مفتوح')}</span>
                        )}
                      </TableCell>
                    ))}
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        )}
      </SectionCard>
    </div>
  )
}

// --- Personas ------------------------------------------------------------------------------------------------------------------

export function EmployeePersonasTab({ env, onOpen }: { env: Env; onOpen: (ref: string) => void }) {
  const { t, L } = useI18n()
  const personas = usePersonas()
  const th = usePersonaThresholds()
  const [cf, setCf] = useState<'all' | 'yes' | 'no'>('yes')
  const [dept, setDept] = useState(ALL)
  const [focus, setFocus] = useState<PersonaId | null>(null)
  const [editing, setEditing] = useState(false)
  const people = EMPLOYEES.filter(
    (e) => e.active && inEnv(env, e.envId) && (cf === 'all' || e.customerFacing === (cf === 'yes')) && (dept === ALL || e.departmentId === dept),
  )
  const counts = PERSONA_ORDER.map((id) => ({ id, n: people.filter((e) => personas.get(e.ref)?.id === id).length })).filter(
    (c) => c.id !== 'no_data' || c.n > 0,
  )
  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center gap-2">
        <Select value={cf} onValueChange={(v) => setCf(v as typeof cf)}>
          <SelectTrigger aria-label={t('Customer-facing', 'يتعامل مع العملاء')} className="h-9 min-w-48">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="yes">{t('Customer-facing employees', 'الموظفون مع العملاء')}</SelectItem>
            <SelectItem value="no">{t('Other employees', 'موظفون آخرون')}</SelectItem>
            <SelectItem value="all">{t('All employees', 'كل الموظفين')}</SelectItem>
          </SelectContent>
        </Select>
        <Select value={dept} onValueChange={setDept}>
          <SelectTrigger aria-label={t('Department', 'القسم')} className="h-9 min-w-40">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL}>{t('All departments', 'كل الأقسام')}</SelectItem>
            {DEPARTMENTS.map((d) => (
              <SelectItem key={d.id} value={d.id}>
                {L(d.name)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <span className="text-muted-foreground text-sm">{t(`${people.length} employees`, `${people.length} موظفاً`)}</span>
        <Button size="sm" variant="outline" className="ms-auto" onClick={() => setEditing(true)}>
          <SlidersHorizontal aria-hidden className="size-4" />
          {t('Adjust the criteria', 'تعديل المعايير')}
        </Button>
      </div>
      <p className="text-muted-foreground text-sm">
        {t(
          'A performance pattern per employee, from work data only: KPI results, skills against the job target, and the trend over the months. Not a personality profile. Open a persona to see who is in it, what it means and how its criteria were set.',
          'نمط أداء لكل موظف، من بيانات العمل فقط: نتائج المؤشرات، والمهارات مقابل مستوى الوظيفة، والاتجاه عبر الأشهر. ليس تحليلاً للشخصية. افتح أي نمط لترى من فيه، وماذا يعني، وكيف وُضعت معاييره.',
        )}
      </p>
      <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
        {counts.map(({ id, n }) => (
          <button
            key={id}
            type="button"
            onClick={() => setFocus(id)}
            className="card hover:ring-foreground/30 flex flex-col gap-2 p-4 text-start transition hover:ring-2"
            aria-label={t(`${PERSONAS[id].name.en}: ${n} employees. Open`, `${PERSONAS[id].name.ar}: ${n} موظفاً. فتح`)}
          >
            <div className="flex items-center justify-between gap-2">
              <StatusBadge tone={PERSONAS[id].tone}>{L(PERSONAS[id].name)}</StatusBadge>
              <span className="text-2xl tabular-nums">{n}</span>
            </div>
            <span className="text-muted-foreground text-xs">{L(personaRule(id, th))}</span>
            <span className="text-sm">{L(PERSONAS[id].action)}</span>
            <span className="text-primary mt-auto inline-flex items-center gap-1 text-xs font-medium">
              {t('See who and why', 'من فيه ولماذا')}
              <ChevronRight aria-hidden className="size-3.5 rtl:rotate-180" />
            </span>
          </button>
        ))}
      </div>

      <Sheet open={!!focus} onOpenChange={(o) => !o && setFocus(null)}>
        <SheetContent className="overflow-y-auto sm:max-w-[46rem]">
          {focus && (
            <PersonaDetail
              id={focus}
              people={people.filter((e) => personas.get(e.ref)?.id === focus)}
              personas={personas}
              onOpen={(ref) => {
                setFocus(null)
                onOpen(ref)
              }}
            />
          )}
        </SheetContent>
      </Sheet>
      {editing && <ThresholdsDialog onClose={() => setEditing(false)} />}
    </div>
  )
}

function PersonaDetail({
  id,
  people,
  personas,
  onOpen,
}: {
  id: PersonaId
  people: typeof EMPLOYEES
  personas: ReturnType<typeof usePersonas>
  onOpen: (ref: string) => void
}) {
  const { t, L } = useI18n()
  const th = usePersonaThresholds()
  const d = PERSONA_DETAIL[id]
  const order = PERSONA_ORDER.indexOf(id) + 1
  return (
    <>
      <SheetHeader>
        <SheetTitle className="flex items-center gap-2">
          <StatusBadge tone={PERSONAS[id].tone}>{L(PERSONAS[id].name)}</StatusBadge>
          <span className="tabular-nums">{t(`${people.length} employees`, `${people.length} موظفاً`)}</span>
        </SheetTitle>
        <SheetDescription>{L(d.who)}</SheetDescription>
      </SheetHeader>
      <div className="flex flex-col gap-5 px-4 pb-6">
        <section className="well flex flex-col gap-2 p-3">
          <h3 className="text-sm font-medium">{t('The rule', 'القاعدة')}</h3>
          <p className="text-sm">{L(personaRule(id, th))}</p>
          <p className="text-muted-foreground text-xs">
            {t(
              `Checked in position ${order} of ${PERSONA_ORDER.length}: an employee gets the first persona whose rule matches, so each employee is in one persona only.`,
              `يُفحص في الترتيب ${order} من ${PERSONA_ORDER.length}: يأخذ الموظف أول نمط تنطبق قاعدته، فيكون كل موظف في نمط واحد فقط.`,
            )}
          </p>
        </section>
        <section className="flex flex-col gap-1">
          <h3 className="text-sm font-medium">{t('Why the criteria sit there', 'لماذا وُضعت المعايير هكذا')}</h3>
          <p className="text-sm">{L(d.why)}</p>
          <p className="text-muted-foreground text-xs">
            {t(
              'The lines can be changed with "Adjust the criteria"; every change is in the audit log.',
              'يمكن تغيير الحدود من "تعديل المعايير"؛ وكل تغيير يُسجّل في سجل التدقيق.',
            )}
          </p>
        </section>
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-medium">{t('How the three signals are calculated', 'كيف تُحسب المؤشرات الثلاثة')}</h3>
          <ul className="flex flex-col gap-1.5 text-sm">
            {SIGNALS_EXPLAINED.map((x) => (
              <li key={x.name.en}>
                <span className="font-medium">{L(x.name)}:</span> {L(x.how)}
              </li>
            ))}
          </ul>
        </section>
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-medium">{t('What to do', 'ماذا نفعل')}</h3>
          <ul className="list-disc ps-5 text-sm">
            {d.actions.map((a) => (
              <li key={a.en}>{L(a)}</li>
            ))}
          </ul>
        </section>
        <section className="flex flex-col gap-2">
          <h3 className="text-sm font-medium">{t('Employees in this persona', 'الموظفون في هذا النمط')}</h3>
          {people.length === 0 ? (
            <p className="text-muted-foreground text-sm">{t('Nobody in this persona for the filters chosen.', 'لا أحد في هذا النمط حسب الفلاتر المختارة.')}</p>
          ) : (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t('Employee', 'الموظف')}</TableHead>
                  <TableHead>{t('Environment', 'البيئة')}</TableHead>
                  <TableHead>{t('Job position', 'المسمى الوظيفي')}</TableHead>
                  <TableHead className="text-end">{t('Results', 'النتائج')}</TableHead>
                  <TableHead className="text-end">{t('Skills', 'المهارات')}</TableHead>
                  <TableHead className="text-end">{t('Trend', 'الاتجاه')}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {people.map((e) => {
                  const s = personas.get(e.ref)!.signals
                  return (
                    <TableRow key={e.ref} className="hover:bg-muted/50 cursor-pointer" onClick={() => onOpen(e.ref)}>
                      <TableCell>
                        <span className="text-primary font-medium">{L(e.name)}</span>
                        <div className="text-muted-foreground font-mono text-xs">{e.ref}</div>
                      </TableCell>
                      <TableCell>{L(envName(e.envId))}</TableCell>
                      <TableCell>{L(jobOf(e.jobId).name)}</TableCell>
                      <TableCell className="text-end tabular-nums">{s.results === null ? '—' : `${Math.round(s.results)}%`}</TableCell>
                      <TableCell className="text-end tabular-nums">{s.skills === null ? '—' : `${Math.round(s.skills)}%`}</TableCell>
                      <TableCell className="text-end tabular-nums">{s.trend === null ? '—' : `${s.trend > 0 ? '+' : ''}${s.trend}`}</TableCell>
                    </TableRow>
                  )
                })}
              </TableBody>
            </Table>
          )}
        </section>
      </div>
    </>
  )
}

function ThresholdsDialog({ onClose }: { onClose: () => void }) {
  const { t } = useI18n()
  const { log } = useAuditActor()
  const current = usePersonaThresholds()
  const [v, setV] = useState<PersonaThresholds>(current)
  const ok = validateThresholds(v)
  const fields: { key: keyof PersonaThresholds; label: string; hint: string }[] = [
    { key: 'high', label: t('High results line, %', 'حد النتائج العالية، %'), hint: t('Star performer and results-driven', 'أداء متميز ويركّز على النتائج') },
    { key: 'gap', label: t('Results gap line, %', 'حد فجوة النتائج، %'), hint: t('Relationship builder: below this', 'بانٍ للعلاقات: أقل من هذا') },
    { key: 'low', label: t('Low results line, %', 'حد النتائج المنخفضة، %'), hint: t('Needs support: below this', 'يحتاج إلى دعم: أقل من هذا') },
    {
      key: 'trend',
      label: t('Trend, points', 'الاتجاه، نقاط'),
      hint: t('Rising or slipping: a change this big or more', 'في تحسّن أو تراجع: تغيّر بهذا الحجم أو أكثر'),
    },
    {
      key: 'skills',
      label: t('Skills at target, %', 'المهارات عند المستهدف، %'),
      hint: t('100 = every skill at the job level', '100 = كل مهارة عند مستوى الوظيفة'),
    },
  ]
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{t('Persona criteria', 'معايير الأنماط')}</DialogTitle>
          <DialogDescription>
            {t('Applies to every employee at once. Saved in the audit log.', 'تُطبّق على كل الموظفين فوراً. تُسجّل في سجل التدقيق.')}
          </DialogDescription>
        </DialogHeader>
        <div className="grid gap-3 sm:grid-cols-2">
          {fields.map((f) => (
            <label key={f.key} className="flex flex-col gap-1 text-sm">
              {f.label}
              <Input type="number" value={v[f.key]} onChange={(e) => setV({ ...v, [f.key]: Number(e.target.value) })} />
              <span className="text-muted-foreground text-xs">{f.hint}</span>
            </label>
          ))}
        </div>
        {!ok && (
          <p role="alert" className="text-destructive text-sm">
            {t(
              'Keep low < gap ≤ high ≤ 100, trend between 1 and 50, skills between 50 and 150.',
              'يجب أن يكون المنخفض < الفجوة ≤ العالي ≤ 100، والاتجاه بين 1 و50، والمهارات بين 50 و150.',
            )}
          </p>
        )}
        <DialogFooter>
          <Button variant="ghost" onClick={() => setV(DEFAULT_THRESHOLDS)}>
            {t('Back to defaults', 'الرجوع للافتراضي')}
          </Button>
          <Button variant="outline" onClick={onClose}>
            {t('Cancel', 'إلغاء')}
          </Button>
          <Button
            disabled={!ok}
            onClick={() => {
              savePersonaThresholds(v)
              log('hr_persona_thresholds_changed', {
                en: `Persona criteria: high ${v.high}%, gap ${v.gap}%, low ${v.low}%, trend ${v.trend}, skills ${v.skills}%`,
                ar: `معايير الأنماط: العالي ${v.high}%، الفجوة ${v.gap}%، المنخفض ${v.low}%، الاتجاه ${v.trend}، المهارات ${v.skills}%`,
              })
              onClose()
            }}
          >
            {t('Save', 'حفظ')}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

// --- Odoo connection -----------------------------------------------------------------------------------------------------------

export function OdooConnectionTab() {
  const { t, L } = useI18n()
  const gaps = KPIS.filter((k) => k.source === 'not_recorded')
  const crmJobs = [...new Set(KPIS.filter((k) => k.source === 'crm').map((k) => k.jobId))]
  const crmPeople = EMPLOYEES.filter((e) => e.active && crmJobs.includes(e.jobId))
  const linked = crmPeople.filter((e) => e.crmUserId)
  const fmt = (iso?: string) =>
    iso ? new Date(iso).toLocaleString('en-GB', { timeZone: 'Asia/Dubai', day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit' }) : '—'
  return (
    <div className="flex flex-col gap-4">
      <SectionCard
        title={t('Data sources', 'مصادر البيانات')}
        description={t(
          'What the portal reads, from which system, and the last sync (every 15 minutes). Read-only. Nothing is typed in or uploaded from a file.',
          'ما تقرأه البوابة، ومن أي نظام، وآخر مزامنة (كل 15 دقيقة). قراءة فقط. لا شيء يُدخل يدوياً أو يُرفع من ملف.',
        )}
        contentClassName={IN_CARD}
      >
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t('Data', 'البيانات')}</TableHead>
              <TableHead>{t('System and model', 'النظام والموديل')}</TableHead>
              <TableHead className="text-end">{t('Records', 'السجلات')}</TableHead>
              <TableHead>{t('Last sync (Gulf time)', 'آخر مزامنة (توقيت الخليج)')}</TableHead>
              <TableHead>{t('Status', 'الحالة')}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {ODOO_MODELS.map((m) => (
              <TableRow key={m.model}>
                <TableCell>{L(m.label)}</TableCell>
                <TableCell className="font-mono text-xs">{m.model.startsWith('CRM') ? m.model : `Odoo · ${m.model}`}</TableCell>
                <TableCell className="text-end tabular-nums">{m.state === 'not_connected' ? '—' : m.records.toLocaleString('en')}</TableCell>
                <TableCell className="tabular-nums">{fmt(m.lastSync)}</TableCell>
                <TableCell>
                  <StatusBadge tone={m.state === 'ok' ? 'success' : m.state === 'late' ? 'warning' : 'danger'}>
                    {m.state === 'ok' ? t('Up to date', 'محدّث') : m.state === 'late' ? t('Late', 'متأخر') : t('Not connected', 'غير مربوط')}
                  </StatusBadge>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </SectionCard>
      <div className="grid gap-4 lg:grid-cols-2">
        <SectionCard
          title={t('Where each KPI is read from', 'من أين يُقرأ كل مؤشر')}
          description={t(
            'Odoo holds what each job is measured on (KPI, weight, target, cycle) and the appraisals. The actual result is read from the system that records the work: the CRM for sales, leasing and After-Sales (the same records as the Sales agents report), Odoo for HR and purchasing.',
            'Odoo يحمل ما تُقاس عليه كل وظيفة (المؤشر، الوزن، المستهدف، الدورة) والتقييمات. والنتيجة الفعلية تُقرأ من النظام الذي يسجّل العمل: CRM للمبيعات والتأجير وما بعد البيع (نفس سجلات تقرير وكلاء المبيعات)، وOdoo للموارد البشرية والمشتريات.',
          )}
          contentClassName={IN_CARD}
        >
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t('KPI', 'المؤشر')}</TableHead>
                <TableHead>{t('Job position', 'المسمى الوظيفي')}</TableHead>
                <TableHead>{t('Read from', 'يُقرأ من')}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {KPIS.filter((k) => k.type === 'quantitative').map((k) => (
                <TableRow key={k.id}>
                  <TableCell>{L(k.name)}</TableCell>
                  <TableCell>{L(jobOf(k.jobId).name)}</TableCell>
                  <TableCell>
                    {k.source === 'not_recorded' ? <StatusBadge tone="warning">{L(KPI_SOURCE_LABEL[k.source])}</StatusBadge> : L(KPI_SOURCE_LABEL[k.source])}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </SectionCard>
        <div className="flex flex-col gap-4">
          <SectionCard
            title={t('Employees linked to the CRM', 'الموظفون المربوطون بـ CRM')}
            description={t(
              'Each employee measured by the CRM needs their CRM user id in Odoo (matched on the work email). Without it their CRM KPIs stay empty; nothing is guessed.',
              'كل موظف تقيسه CRM يحتاج رقم مستخدمه في CRM داخل Odoo (المطابقة بالبريد الوظيفي). بدونه تبقى مؤشرات CRM فارغة؛ لا شيء يُفترض.',
            )}
          >
            <p className="text-2xl tabular-nums">
              {linked.length} / {crmPeople.length}
            </p>
            {crmPeople.length > linked.length && (
              <p className="text-muted-foreground mt-1 text-sm">
                {t(`${crmPeople.length - linked.length} not linked yet: `, `${crmPeople.length - linked.length} غير مربوطين بعد: `)}
                {crmPeople
                  .filter((e) => !e.crmUserId)
                  .slice(0, 6)
                  .map((e) => `${L(e.name)} (${L(jobOf(e.jobId).name)})`)
                  .join(' · ')}
                {crmPeople.length - linked.length > 6 ? ' …' : ''}
              </p>
            )}
          </SectionCard>
          <SectionCard
            title={t(`KPIs no system records yet (${gaps.length})`, `مؤشرات لا يسجّلها أي نظام بعد (${gaps.length})`)}
            description={t(
              'Defined for a job but no system holds the result. HR decides where it is recorded (Odoo) before it is measured.',
              'معرّفة لوظيفة لكن لا يوجد نظام يحمل النتيجة. الموارد البشرية تقرر أين تُسجّل (Odoo) قبل قياسها.',
            )}
          >
            <ul className="flex flex-col gap-2 text-sm">
              {gaps.map((k) => (
                <li key={k.id} className="flex justify-between gap-3">
                  <span>{L(k.name)}</span>
                  <span className="text-muted-foreground">{L(jobOf(k.jobId).name)}</span>
                </li>
              ))}
            </ul>
          </SectionCard>
        </div>
      </div>
    </div>
  )
}
