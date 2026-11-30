import { toast } from 'sonner'
import { useMemo, useState } from 'react'
import { Pencil, Plus, Search } from 'lucide-react'
import { useI18n } from '@/i18n'
import { useRole } from '@/auth/RoleContext'
import { useAuditActor } from '@/auth/useAuditActor'
import { ENVIRONMENTS } from '@/data/environments'
import {
  CONTRACT_LABEL,
  employeeOf,
  type HrEmployee,
  DEPARTMENTS,
  EMPLOYEES,
  JOBS,
  KPIS,
  KPI_CYCLE_LABEL,
  KPI_SCORES,
  KPI_SOURCE_LABEL,
  PERIODS,
  departmentOf,
  jobOf,
  type KpiType,
} from '@/data/hrPeople'
import {
  saveStageMap,
  useStageMap,
  type StageMapRow,
  AREA_LABEL,
  EVENTS,
  REQUEST_TYPES,
  SLA_NOW,
  SLA_RECORDS,
  eventLabel,
  saveSlaRule,
  switchSlaRule,
  useSlaRules,
  type SlaArea,
  type SlaRule,
} from '@/data/hrSla'
import { useRules } from '@/services/queriesV40'
import { calendarFromRules } from '@/utils/ruleValues'
import { summarizeRule, validateRule, type SlaStatus } from '@/utils/hrSla'
import type { EnvId } from '@/types'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { Checkbox } from '@/components/ui/checkbox'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Segmented } from '@/components/ui/segmented'
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table'
import { KpiTile } from '@/components/common/KpiTile'
import { SectionCard } from '@/components/common/SectionCard'
import { StatusBadge } from '@/components/common/StatusBadge'
import { EmptyState } from '@/components/common/EmptyState'
import { IN_CARD } from '@/pages/settings/SubPageHeader'
import { ExportButton } from '@/components/common/ExportButton'
import { downloadCsv } from '@/utils/csv'
import { PERSONAS, PERSONA_ORDER, type PersonaId } from '@/utils/employeePersona'
import { usePersonas } from './HrProfileTabs'

/**
 * HR performance, the Odoo tabs (29 Nov, owner): Employees, Performance (KPIs and soft skills per job position), and SLAs and KPIs
 * (rules HR sets here; the portal works out met and breached by itself from the Odoo events). Every view follows the environment
 * chosen on the page (Dubai, Abu Dhabi, PSI Assets, PSI-AI). Backend: HR-Odoo-Performance-and-SLA-Backend-Spec.md.
 */
type Env = EnvId | 'all'
const ALL = 'all'
const envName = (id: EnvId) => ENVIRONMENTS.find((e) => e.id === id)?.name

function Pick<T extends string>({
  value,
  onChange,
  label,
  items,
}: {
  value: T
  onChange: (v: T) => void
  label: string
  items: { value: T; label: string }[]
}) {
  return (
    <Select value={value} onValueChange={(v) => onChange(v as T)}>
      <SelectTrigger aria-label={label} className="h-9 min-w-40">
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {items.map((i) => (
          <SelectItem key={i.value} value={i.value}>
            {i.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

// --- Employees ------------------------------------------------------------------------------------------------------------------

export function EmployeesTab({ env, onOpen }: { env: Env; onOpen: (ref: string) => void }) {
  const { t, L } = useI18n()
  const personas = usePersonas()
  const [q, setQ] = useState('')
  const [division, setDivision] = useState(ALL)
  const [dept, setDept] = useState(ALL)
  const [cf, setCf] = useState<'all' | 'yes' | 'no'>('all')
  const [state, setState] = useState<'active' | 'departed' | 'all'>('active')
  const [persona, setPersona] = useState<PersonaId | 'all'>('all')
  const [limit, setLimit] = useState(40)
  const divisions = [...new Map(DEPARTMENTS.map((d) => [d.division.en, d.division])).values()]
  const needle = q.trim().toLowerCase()
  const digits = needle.replace(/\D/g, '')
  const matches = (e: HrEmployee) => {
    if (!needle) return true
    const d = departmentOf(e.departmentId)
    const hay = [e.ref, e.name.en, e.name.ar, e.email, d.name.en, d.name.ar, d.division.en, d.division.ar, jobOf(e.jobId).name.en, jobOf(e.jobId).name.ar]
    return hay.some((h) => h.toLowerCase().includes(needle)) || (digits.length >= 3 && e.phone.replace(/\D/g, '').includes(digits))
  }
  const rows = EMPLOYEES.filter(
    (e) =>
      (env === ALL || e.envId === env) &&
      (division === ALL || departmentOf(e.departmentId).division.en === division) &&
      (dept === ALL || e.departmentId === dept) &&
      (cf === 'all' || e.customerFacing === (cf === 'yes')) &&
      (state === 'all' || e.active === (state === 'active')) &&
      (persona === 'all' || personas.get(e.ref)?.id === persona) &&
      matches(e),
  )
  const inEnv = EMPLOYEES.filter((e) => (env === ALL || e.envId === env) && e.active)
  const exportRows = () =>
    downloadCsv(
      `psi-employees-${env}-${new Date().toISOString().slice(0, 10)}.csv`,
      rows.map((e) => {
        const d = departmentOf(e.departmentId)
        const p = personas.get(e.ref)
        const m = employeeOf(e.managerRef)
        return {
          reference: e.ref,
          name: e.name.en,
          email: e.email,
          phone: e.phone,
          environment: L(envName(e.envId) ?? { en: e.envId, ar: e.envId }),
          division: d.division.en,
          department: d.name.en,
          job: jobOf(e.jobId).name.en,
          grade: e.grade,
          contract: CONTRACT_LABEL[e.contractType].en,
          manager: m ? `${m.ref} ${m.name.en}` : '',
          customer_facing: e.customerFacing ? 'yes' : 'no',
          joined: e.joinedOn,
          status: e.active ? 'active' : 'departed',
          persona: p ? PERSONAS[p.id].name.en : '',
          results_pct: p?.signals.results === null || !p ? '' : Math.round(p.signals.results),
          skills_vs_target_pct: p?.signals.skills === null || !p ? '' : Math.round(p.signals.skills),
          trend_points: p?.signals.trend ?? '',
        }
      }),
    )
  return (
    <div className="flex flex-col gap-4">
      <div className="grid gap-3 sm:grid-cols-3">
        <KpiTile label={t('Active employees', 'الموظفون النشطون')} value={inEnv.length} />
        <KpiTile label={t('Customer-facing', 'يتعاملون مع العملاء')} value={inEnv.filter((e) => e.customerFacing).length} accent="var(--info)" />
        <KpiTile label={t('Not customer-facing', 'لا يتعاملون مع العملاء')} value={inEnv.filter((e) => !e.customerFacing).length} />
      </div>
      <SectionCard
        title={t('Employees (Odoo)', 'الموظفون (Odoo)')}
        description={t(
          'Every employee in Odoo, tagged customer-facing or not by department. Click a row to open the full profile. Sample data until Odoo is connected.',
          'كل الموظفين في Odoo، مع وسم "يتعامل مع العملاء" حسب القسم. اضغط على أي صف لفتح الملف الكامل. بيانات تجريبية حتى ربط Odoo.',
        )}
        actions={
          <ExportButton
            size="sm"
            variant="outline"
            what={{ en: 'the HR employees list', ar: 'قائمة موظفي الموارد البشرية' }}
            onExport={exportRows}
            disabled={!rows.length}
          >
            {t(`Export (${rows.length})`, `تصدير (${rows.length})`)}
          </ExportButton>
        }
      >
        <div className="mb-3 flex flex-col gap-2">
          <div className="relative">
            <Search aria-hidden className="text-muted-foreground pointer-events-none absolute start-3 top-1/2 size-4 -translate-y-1/2" />
            <Input
              type="search"
              value={q}
              onChange={(e) => {
                setQ(e.target.value)
                setLimit(40)
              }}
              placeholder={t(
                'Search by employee number, name, email, phone, department or division',
                'ابحث بالرقم الوظيفي أو الاسم أو البريد أو الهاتف أو القسم أو القطاع',
              )}
              aria-label={t('Search employees', 'البحث عن موظف')}
              className="ps-9"
            />
          </div>
          <div className="flex flex-wrap gap-2">
            <Pick
              value={division}
              onChange={(v) => {
                setDivision(v)
                setDept(ALL)
              }}
              label={t('Division', 'القطاع')}
              items={[{ value: ALL, label: t('All divisions', 'كل القطاعات') }, ...divisions.map((d) => ({ value: d.en, label: L(d) }))]}
            />
            <Pick
              value={dept}
              onChange={setDept}
              label={t('Department', 'القسم')}
              items={[
                { value: ALL, label: t('All departments', 'كل الأقسام') },
                ...DEPARTMENTS.filter((d) => division === ALL || d.division.en === division).map((d) => ({ value: d.id, label: L(d.name) })),
              ]}
            />
            <Pick
              value={cf}
              onChange={setCf}
              label={t('Customer-facing', 'يتعامل مع العملاء')}
              items={[
                { value: 'all', label: t('Customer-facing or not', 'مع العملاء أو لا') },
                { value: 'yes', label: t('Customer-facing', 'يتعامل مع العملاء') },
                { value: 'no', label: t('Not customer-facing', 'لا يتعامل مع العملاء') },
              ]}
            />
            <Pick
              value={persona}
              onChange={setPersona}
              label={t('Persona', 'النمط')}
              items={[{ value: 'all', label: t('All personas', 'كل الأنماط') }, ...PERSONA_ORDER.map((id) => ({ value: id, label: L(PERSONAS[id].name) }))]}
            />
            <Pick
              value={state}
              onChange={setState}
              label={t('Status', 'الحالة')}
              items={[
                { value: 'active', label: t('Active', 'نشط') },
                { value: 'departed', label: t('Departed', 'غادر') },
                { value: 'all', label: t('All', 'الكل') },
              ]}
            />
            <span className="text-muted-foreground self-center text-sm">{t(`${rows.length} employees`, `${rows.length} موظفاً`)}</span>
          </div>
        </div>
        <div className={IN_CARD}>
          {rows.length === 0 ? (
            <EmptyState title={t('No employees match', 'لا يوجد موظفون مطابقون')} />
          ) : (
            <div className="overflow-x-auto">
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t('Employee', 'الموظف')}</TableHead>
                    <TableHead>{t('Contact', 'التواصل')}</TableHead>
                    <TableHead>{t('Environment', 'البيئة')}</TableHead>
                    <TableHead>{t('Division · department', 'القطاع · القسم')}</TableHead>
                    <TableHead>{t('Job position', 'المسمى الوظيفي')}</TableHead>
                    <TableHead>{t('Persona', 'النمط')}</TableHead>
                    <TableHead>{t('Customer-facing', 'مع العملاء')}</TableHead>
                    <TableHead>{t('Joined', 'المباشرة')}</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {rows.slice(0, limit).map((e) => {
                    const d = departmentOf(e.departmentId)
                    const n = envName(e.envId)
                    const p = personas.get(e.ref)
                    return (
                      <TableRow key={e.ref} className="hover:bg-muted/50 cursor-pointer" onClick={() => onOpen(e.ref)}>
                        <TableCell>
                          <button
                            type="button"
                            className="text-start font-medium hover:underline"
                            onClick={(ev) => {
                              ev.stopPropagation()
                              onOpen(e.ref)
                            }}
                          >
                            {L(e.name)}
                          </button>
                          <div className="text-muted-foreground font-mono text-xs">
                            {e.ref}
                            {!e.active && <span className="ms-2 font-sans">{t('departed', 'غادر')}</span>}
                          </div>
                        </TableCell>
                        <TableCell className="text-xs">
                          <div>{e.email}</div>
                          <div className="text-muted-foreground tabular-nums" dir="ltr">
                            {e.phone}
                          </div>
                        </TableCell>
                        <TableCell>{n ? L(n) : e.envId}</TableCell>
                        <TableCell>
                          {L(d.division)}
                          <div className="text-muted-foreground text-xs">{L(d.name)}</div>
                        </TableCell>
                        <TableCell>{L(jobOf(e.jobId).name)}</TableCell>
                        <TableCell>
                          {p ? (
                            <StatusBadge tone={PERSONAS[p.id].tone}>{L(PERSONAS[p.id].name)}</StatusBadge>
                          ) : (
                            <span className="text-muted-foreground">—</span>
                          )}
                        </TableCell>
                        <TableCell>
                          {e.customerFacing ? (
                            <StatusBadge tone="info">{t('Yes', 'نعم')}</StatusBadge>
                          ) : (
                            <span className="text-muted-foreground">{t('No', 'لا')}</span>
                          )}
                        </TableCell>
                        <TableCell className="tabular-nums">{e.joinedOn.slice(0, 7)}</TableCell>
                      </TableRow>
                    )
                  })}
                </TableBody>
              </Table>
            </div>
          )}
          {rows.length > limit && (
            <Button variant="outline" size="sm" className="mt-3" onClick={() => setLimit((n) => n + 40)}>
              {t(`Show more (${rows.length - limit})`, `عرض المزيد (${rows.length - limit})`)}
            </Button>
          )}
        </div>
      </SectionCard>
    </div>
  )
}

// --- Performance ----------------------------------------------------------------------------------------------------------------

export function PerformanceTab({ env }: { env: Env }) {
  const { t, L } = useI18n()
  const [job, setJob] = useState(JOBS[0].id)
  const [type, setType] = useState<KpiType | 'all'>('all')
  const [cf, setCf] = useState<'all' | 'yes' | 'no'>('all')
  const [period, setPeriod] = useState<string>(PERIODS[PERIODS.length - 1])
  const jobs = JOBS.filter((j) => cf === 'all' || departmentOf(j.departmentId).customerFacing === (cf === 'yes'))
  const jobId = jobs.some((j) => j.id === job) ? job : (jobs[0]?.id ?? job)
  const kpis = KPIS.filter((k) => k.jobId === jobId && (type === 'all' || k.type === type))
  const weightTotal = KPIS.filter((k) => k.jobId === jobId).reduce((s, k) => s + k.weight, 0)

  const rows = kpis.map((k) => {
    // a non-monthly KPI shows its last cycle's result
    const scores = KPI_SCORES.filter((s) => s.kpiId === k.id && (env === ALL || s.envId === env) && (k.cycle === 'monthly' ? s.period === period : true))
    const avg = (xs: number[]) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : null)
    const actual = avg(scores.map((s) => s.actual))
    const score = avg(scores.map((s) => Math.min(100, s.score)))
    const below = scores.filter((s) => s.score < 80).length
    return { k, actual, score, people: new Set(scores.map((s) => s.employeeRef)).size, below }
  })
  const weighted = rows.every((r) => r.score === null)
    ? null
    : Math.round(
        rows.reduce((s, r) => s + (r.score ?? 0) * r.k.weight, 0) /
          Math.max(
            1,
            rows.filter((r) => r.score !== null).reduce((s, r) => s + r.k.weight, 0),
          ),
      )

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center gap-2">
        <Pick
          value={cf}
          onChange={setCf}
          label={t('Customer-facing', 'يتعامل مع العملاء')}
          items={[
            { value: 'all', label: t('All positions', 'كل الوظائف') },
            { value: 'yes', label: t('Customer-facing positions', 'وظائف مع العملاء') },
            { value: 'no', label: t('Other positions', 'وظائف أخرى') },
          ]}
        />
        <Pick value={jobId} onChange={setJob} label={t('Job position', 'المسمى الوظيفي')} items={jobs.map((j) => ({ value: j.id, label: L(j.name) }))} />
        <Segmented<KpiType | 'all'>
          label={t('KPI type', 'نوع المؤشر')}
          variant="pressed"
          value={type}
          onValueChange={setType}
          options={[
            { value: 'all', label: t('All', 'الكل') },
            { value: 'quantitative', label: t('Quantitative', 'كمّي') },
            { value: 'soft_skill', label: t('Soft skills', 'مهارات شخصية') },
          ]}
        />
        <Pick value={period} onChange={setPeriod} label={t('Month', 'الشهر')} items={PERIODS.map((p) => ({ value: p, label: p }))} />
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        <KpiTile label={t('Weighted score', 'الدرجة الموزونة')} value={weighted ?? '—'} unit={weighted !== null ? '%' : undefined} />
        <KpiTile
          label={t('KPIs for this position', 'مؤشرات هذه الوظيفة')}
          value={KPIS.filter((k) => k.jobId === jobId).length}
          sub={t(`Weights total ${weightTotal}%`, `مجموع الأوزان ${weightTotal}%`)}
        />
        <KpiTile
          label={t('Not recorded anywhere', 'غير مسجّلة في أي نظام')}
          value={KPIS.filter((k) => k.jobId === jobId && k.source === 'not_recorded').length}
          accent={KPIS.some((k) => k.jobId === jobId && k.source === 'not_recorded') ? 'var(--warning)' : undefined}
        />
      </div>
      <SectionCard
        title={t('KPIs and soft skills', 'المؤشرات والمهارات الشخصية')}
        description={t(
          'Defined per job position in Odoo, with weight, objective, target and cycle. The result is the average of the employees in the environment chosen.',
          'معرّفة لكل وظيفة في Odoo مع الوزن والهدف والمستهدف والدورة. النتيجة هي متوسط الموظفين في البيئة المختارة.',
        )}
      >
        <div className={IN_CARD}>
          {rows.length === 0 ? (
            <EmptyState title={t('No KPIs of this type', 'لا مؤشرات من هذا النوع')} />
          ) : (
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t('KPI', 'المؤشر')}</TableHead>
                  <TableHead>{t('Type', 'النوع')}</TableHead>
                  <TableHead>{t('Objective', 'الهدف الاستراتيجي')}</TableHead>
                  <TableHead className="text-end">{t('Weight', 'الوزن')}</TableHead>
                  <TableHead className="text-end">{t('Target', 'المستهدف')}</TableHead>
                  <TableHead className="text-end">{t('Actual', 'الفعلي')}</TableHead>
                  <TableHead className="text-end">{t('Score', 'الدرجة')}</TableHead>
                  <TableHead className="text-end">{t('Below 80%', 'أقل من 80%')}</TableHead>
                  <TableHead>{t('Cycle', 'الدورة')}</TableHead>
                  <TableHead>{t('Source', 'المصدر')}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {rows.map(({ k, actual, score, people, below }) => (
                  <TableRow key={k.id}>
                    <TableCell className="font-medium">{L(k.name)}</TableCell>
                    <TableCell>{k.type === 'quantitative' ? t('Quantitative', 'كمّي') : t('Soft skill', 'مهارة شخصية')}</TableCell>
                    <TableCell>{L(k.objective)}</TableCell>
                    <TableCell className="text-end tabular-nums">{k.weight}%</TableCell>
                    <TableCell className="text-end tabular-nums">
                      {k.higherIsBetter ? '' : '≤ '}
                      {k.target} {k.unit}
                    </TableCell>
                    <TableCell className="text-end tabular-nums">{actual === null ? '—' : `${Math.round(actual * 10) / 10} ${k.unit}`}</TableCell>
                    <TableCell className="text-end tabular-nums">
                      {score === null ? (
                        '—'
                      ) : (
                        <StatusBadge tone={score >= 90 ? 'success' : score >= 80 ? 'neutral' : 'warning'}>{Math.round(score)}%</StatusBadge>
                      )}
                    </TableCell>
                    <TableCell className="text-end tabular-nums">{score === null ? '—' : `${below} / ${people}`}</TableCell>
                    <TableCell>{L(KPI_CYCLE_LABEL[k.cycle])}</TableCell>
                    <TableCell>
                      {k.source === 'not_recorded' ? <StatusBadge tone="warning">{L(KPI_SOURCE_LABEL[k.source])}</StatusBadge> : L(KPI_SOURCE_LABEL[k.source])}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </div>
      </SectionCard>
    </div>
  )
}

// --- SLAs and KPIs (settings) ---------------------------------------------------------------------------------------------------

const STATUS_TONE: Record<SlaStatus, 'success' | 'danger' | 'neutral' | 'warning'> = {
  met: 'success',
  breached: 'danger',
  on_track: 'neutral',
  at_risk: 'warning',
  overdue: 'danger',
}

export function SlaSettingsTab({ env, since }: { env: Env; since: number }) {
  const { t, L } = useI18n()
  const { role } = useRole()
  const { log } = useAuditActor()
  const rules = useSlaRules()
  // the working week and holidays from Settings, Rules (backend: calendar and holidays from the rules setting)
  const rulesBag = useRules()
  const canEdit = role.id === 'hrmgr' || role.id === 'admin' || role.id === 'useradmin'
  const [area, setArea] = useState<SlaArea | 'all'>('all')
  const [editing, setEditing] = useState<SlaRule | null>(null)
  const [open, setOpen] = useState<string | null>(null)

  const summaries = useMemo(
    () =>
      rules
        .filter((r) => area === 'all' || r.area === area)
        .map((r) => ({ ...summarizeRule(r, SLA_RECORDS, SLA_NOW, { env, since, cal: calendarFromRules(rulesBag) }), active: r.active })),
    [rules, area, env, since, rulesBag],
  )
  const live = summaries.filter((s) => s.active)
  const totals = live.reduce((a, s) => ({ met: a.met + s.met, breached: a.breached + s.breached, risk: a.risk + s.atRisk, over: a.over + s.overdue }), {
    met: 0,
    breached: 0,
    risk: 0,
    over: 0,
  })
  const unit = (r: SlaRule, n: number) => (r.unit === 'hours' ? t(`${n} h`, `${n} ساعة`) : t(`${n} working days`, `${n} أيام عمل`))

  // 30 Nov: with the backend on the server checks and keeps the rule, gives a new rule its id and re-measures the records; its refusal is shown
  const save = async (r: SlaRule) => {
    const exists = rules.some((x) => x.id === r.id)
    let saved: SlaRule
    try {
      saved = await saveSlaRule(r)
    } catch (e) {
      toast.error(e instanceof Error ? e.message : t('Could not save the rule.', 'تعذّر حفظ القاعدة.'))
      return
    }
    log(
      exists ? 'hr_sla_rule_edited' : 'hr_sla_rule_added',
      exists
        ? { en: `Changed the HR SLA "${saved.name.en}"`, ar: `عدّل اتفاقية الخدمة "${saved.name.ar || saved.name.en}"` }
        : { en: `Added the HR SLA "${saved.name.en}"`, ar: `أضاف اتفاقية الخدمة "${saved.name.ar || saved.name.en}"` },
    )
    setEditing(null)
  }
  const toggle = async (r: SlaRule, active: boolean) => {
    try {
      await switchSlaRule(r, active)
    } catch (e) {
      toast.error(e instanceof Error ? e.message : t('Could not switch the rule.', 'تعذّر تغيير حالة القاعدة.'))
      return
    }
    log('hr_sla_rule_switched', {
      en: `${active ? 'Switched on' : 'Switched off'} the HR SLA "${r.name.en}"`,
      ar: `${active ? 'فعّل' : 'أوقف'} اتفاقية الخدمة "${r.name.ar || r.name.en}"`,
    })
  }

  return (
    <div className="flex flex-col gap-4">
      <div className="grid gap-3 sm:grid-cols-4">
        <KpiTile label={t('Met', 'ضمن المستهدف')} value={totals.met} accent="var(--success)" />
        <KpiTile label={t('Breached', 'تجاوز المستهدف')} value={totals.breached} accent="var(--destructive)" />
        <KpiTile label={t('Open, at risk', 'مفتوحة، معرضة للتجاوز')} value={totals.risk} accent="var(--warning)" />
        <KpiTile label={t('Open, already overdue', 'مفتوحة، متأخرة')} value={totals.over} accent="var(--destructive)" />
      </div>
      <SectionCard
        title={t('SLAs and KPIs for HR operations', 'اتفاقيات مستوى الخدمة ومؤشرات عمليات الموارد البشرية')}
        description={t(
          'Set here, not in Odoo: when the clock starts and stops, the target and the environments. The portal reads the Odoo events and works out by itself what met the target and what breached it. Working days and holidays come from Settings, Rules.',
          'تُضبط هنا لا في Odoo: متى يبدأ العدّ ومتى يتوقف، والمستهدف، والبيئات. البوابة تقرأ أحداث Odoo وتحسب لوحدها ما التزم وما تجاوز. أيام العمل والعطل من الإعدادات، القواعد.',
        )}
        actions={
          <div className="flex flex-wrap gap-2">
            <Pick
              value={area}
              onChange={setArea}
              label={t('Area', 'المجال')}
              items={[
                { value: 'all', label: t('All areas', 'كل المجالات') },
                ...(Object.keys(AREA_LABEL) as SlaArea[]).map((a) => ({ value: a, label: L(AREA_LABEL[a]) })),
              ]}
            />
            {canEdit && (
              <Button
                size="sm"
                onClick={() =>
                  setEditing({
                    id: `sla-${Date.now()}`,
                    name: { en: '', ar: '' },
                    area: area === 'all' ? 'recruitment' : area,
                    startEvent: EVENTS[area === 'all' ? 'recruitment' : area][0].id,
                    endEvent: EVENTS[area === 'all' ? 'recruitment' : area].at(-1)!.id,
                    target: 5,
                    unit: 'working_days',
                    warnPct: 80,
                    envs: [],
                    requestTypes: [],
                    active: true,
                  })
                }
              >
                <Plus aria-hidden className="size-4" />
                {t('New SLA', 'اتفاقية جديدة')}
              </Button>
            )}
          </div>
        }
      >
        <div className={IN_CARD}>
          {!canEdit && (
            <p className="text-muted-foreground mb-3 text-sm">
              {t(
                'Only the HR director, the Super admin and the Admin can add or change these rules.',
                'فقط مدير الموارد البشرية والمدير العام للنظام ومدير المستخدمين يمكنهم إضافة هذه القواعد أو تعديلها.',
              )}
            </p>
          )}
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t('SLA', 'الاتفاقية')}</TableHead>
                <TableHead className="text-end">{t('Target', 'المستهدف')}</TableHead>
                <TableHead className="text-end">{t('Compliance', 'الالتزام')}</TableHead>
                <TableHead className="text-end">{t('Median', 'الوسيط')}</TableHead>
                <TableHead className="text-end">{t('Breached', 'تجاوز')}</TableHead>
                <TableHead className="text-end">{t('Open at risk / overdue', 'مفتوحة معرضة / متأخرة')}</TableHead>
                <TableHead>{t('On', 'مفعّلة')}</TableHead>
                <TableHead />
              </TableRow>
            </TableHeader>
            <TableBody>
              {summaries.map((s) => {
                const r = s.rule
                return (
                  <TableRow key={r.id} className={s.active ? '' : 'opacity-60'}>
                    <TableCell>
                      <button type="button" className="text-start font-medium hover:underline" onClick={() => setOpen(open === r.id ? null : r.id)}>
                        {L(r.name)}
                      </button>
                      <div className="text-muted-foreground text-xs">
                        {L(eventLabel(r.area, r.startEvent))} → {L(eventLabel(r.area, r.endEvent))}
                      </div>
                      <div className="text-muted-foreground text-xs">
                        {L(AREA_LABEL[r.area])}
                        {r.envs.length ? ` · ${r.envs.map((e) => L(envName(e) ?? { en: e, ar: e })).join(', ')}` : ` · ${t('all environments', 'كل البيئات')}`}
                        {r.requestTypes.length
                          ? ` · ${r.requestTypes.map((x) => L(REQUEST_TYPES.find((q) => q.id === x)?.label ?? { en: x, ar: x })).join(', ')}`
                          : ''}
                      </div>
                    </TableCell>
                    <TableCell className="text-end tabular-nums">{unit(r, r.target)}</TableCell>
                    <TableCell className="text-end tabular-nums">
                      {s.compliance === null ? (
                        '—'
                      ) : (
                        <StatusBadge tone={s.compliance >= 90 ? 'success' : s.compliance >= 75 ? 'warning' : 'danger'}>{s.compliance}%</StatusBadge>
                      )}
                    </TableCell>
                    <TableCell className="text-end tabular-nums">{s.median === null ? '—' : unit(r, Math.round(s.median * 10) / 10)}</TableCell>
                    <TableCell className="text-end tabular-nums">{s.breached}</TableCell>
                    <TableCell className="text-end tabular-nums">
                      {s.atRisk} / {s.overdue}
                    </TableCell>
                    <TableCell>
                      <Switch checked={r.active} disabled={!canEdit} onCheckedChange={(v) => toggle(r, v)} aria-label={t('Rule on', 'القاعدة مفعّلة')} />
                    </TableCell>
                    <TableCell>
                      {canEdit && (
                        <Button variant="ghost" size="icon" aria-label={t('Edit', 'تعديل')} onClick={() => setEditing(r)}>
                          <Pencil aria-hidden className="size-4" />
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                )
              })}
            </TableBody>
          </Table>
        </div>
      </SectionCard>

      {open &&
        (() => {
          const s = summaries.find((x) => x.rule.id === open)
          if (!s) return null
          const list = s.rows.filter((x) => x.status !== 'met' && x.status !== 'on_track').sort((a, b) => b.value - a.value)
          return (
            <SectionCard
              title={t(`Records needing attention: ${s.rule.name.en}`, `سجلات تحتاج متابعة: ${s.rule.name.ar || s.rule.name.en}`)}
              description={t('Breached, overdue or at risk, worst first.', 'متجاوزة أو متأخرة أو معرضة، الأسوأ أولاً.')}
            >
              <div className={IN_CARD}>
                {list.length === 0 ? (
                  <EmptyState title={t('Nothing breached or at risk', 'لا تجاوز ولا خطر')} />
                ) : (
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>{t('Odoo record', 'سجل Odoo')}</TableHead>
                        <TableHead>{t('Environment', 'البيئة')}</TableHead>
                        <TableHead>{t('Started', 'بدأ')}</TableHead>
                        <TableHead className="text-end">{t('Elapsed', 'المدة')}</TableHead>
                        <TableHead>{t('Status', 'الحالة')}</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {list.slice(0, 30).map((x) => (
                        <TableRow key={x.record.id}>
                          <TableCell className="font-mono text-xs">{x.record.id}</TableCell>
                          <TableCell>{L(envName(x.record.envId) ?? { en: x.record.envId, ar: x.record.envId })}</TableCell>
                          <TableCell className="tabular-nums">{x.record.events[s.rule.startEvent].slice(0, 10)}</TableCell>
                          <TableCell className="text-end tabular-nums">{unit(s.rule, Math.round(x.value * 10) / 10)}</TableCell>
                          <TableCell>
                            <StatusBadge tone={STATUS_TONE[x.status]}>
                              {x.status === 'breached'
                                ? t('Breached', 'تجاوز')
                                : x.status === 'overdue'
                                  ? t('Open, overdue', 'مفتوح، متأخر')
                                  : t('Open, at risk', 'مفتوح، معرض')}
                            </StatusBadge>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                )}
              </div>
            </SectionCard>
          )
        })()}

      <StageMapCard canEdit={canEdit} />

      {editing && <RuleDialog rule={editing} onCancel={() => setEditing(null)} onSave={save} />}
    </div>
  )
}

function StageMapCard({ canEdit }: { canEdit: boolean }) {
  const { t, L } = useI18n()
  const map = useStageMap()
  const { log } = useAuditActor()
  const eventsFor = (model: StageMapRow['model']) => [
    ...(model === 'hr.applicant' ? EVENTS.recruitment : EVENTS.requests).map((e) => ({ value: e.id, label: L(e.label) })),
    { value: 'cancelled', label: t('Refused or cancelled (not measured)', 'مرفوض أو ملغى (لا يُقاس)') },
    { value: 'ignore', label: t('Does not move any clock', 'لا يؤثر على أي عدّاد') },
  ]
  return (
    <SectionCard
      title={t('Odoo stages → SLA events', 'مراحل Odoo ← أحداث اتفاقيات الخدمة')}
      description={t(
        'Which Odoo stage starts or stops which clock. If HR renames or adds a stage in Odoo, point it here; the rules keep working.',
        'أي مرحلة في Odoo تبدأ أو توقف أي عدّاد. إذا غيّرت الموارد البشرية اسم مرحلة أو أضافت مرحلة في Odoo، تُربط هنا وتستمر القواعد بالعمل.',
      )}
      contentClassName={IN_CARD}
    >
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t('Odoo stage', 'مرحلة Odoo')}</TableHead>
            <TableHead>{t('Odoo model', 'موديل Odoo')}</TableHead>
            <TableHead>{t('Portal event', 'حدث البوابة')}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {map.map((row, i) => (
            <TableRow key={row.model + row.odooStage}>
              <TableCell>{row.odooStage}</TableCell>
              <TableCell className="font-mono text-xs">{row.model}</TableCell>
              <TableCell>
                {canEdit ? (
                  <Pick
                    value={row.event}
                    label={t('Portal event', 'حدث البوابة')}
                    items={eventsFor(row.model)}
                    onChange={(v) => {
                      saveStageMap(map.map((x, j) => (j === i ? { ...x, event: v } : x)))
                      log('hr_sla_rule_edited', { en: `Mapped the Odoo stage "${row.odooStage}" to ${v}`, ar: `ربط مرحلة Odoo "${row.odooStage}" بالحدث ${v}` })
                    }}
                  />
                ) : (
                  eventsFor(row.model).find((e) => e.value === row.event)?.label
                )}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </SectionCard>
  )
}

function RuleDialog({ rule, onCancel, onSave }: { rule: SlaRule; onCancel: () => void; onSave: (r: SlaRule) => void }) {
  const { t, L } = useI18n()
  const [r, setR] = useState<SlaRule>(rule)
  const issues = validateRule(r)
  const set = (p: Partial<SlaRule>) => setR((x) => ({ ...x, ...p }))
  const events = EVENTS[r.area]
  const field = 'flex flex-col gap-1.5 text-sm'
  return (
    <Dialog open onOpenChange={(o) => !o && onCancel()}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>{rule.name.en ? t('Edit SLA', 'تعديل الاتفاقية') : t('New SLA', 'اتفاقية جديدة')}</DialogTitle>
          <DialogDescription>
            {t('The portal applies it to the Odoo records straight away; no developer needed.', 'تطبقها البوابة على سجلات Odoo فوراً؛ دون الحاجة لمطوّر.')}
          </DialogDescription>
        </DialogHeader>
        <div className="grid gap-3 sm:grid-cols-2">
          <label className={field}>
            {t('Name (English)', 'الاسم (إنجليزي)')}
            <Input value={r.name.en} onChange={(e) => set({ name: { ...r.name, en: e.target.value } })} />
          </label>
          <label className={field}>
            {t('Name (Arabic)', 'الاسم (عربي)')}
            <Input dir="rtl" value={r.name.ar} onChange={(e) => set({ name: { ...r.name, ar: e.target.value } })} />
          </label>
          <div className={field}>
            {t('Area', 'المجال')}
            <Pick
              value={r.area}
              onChange={(a) => set({ area: a, startEvent: EVENTS[a][0].id, endEvent: EVENTS[a].at(-1)!.id, requestTypes: [] })}
              label={t('Area', 'المجال')}
              items={(Object.keys(AREA_LABEL) as SlaArea[]).map((a) => ({ value: a, label: L(AREA_LABEL[a]) }))}
            />
          </div>
          <div className={field}>
            {t('Unit', 'الوحدة')}
            <Pick
              value={r.unit}
              onChange={(u) => set({ unit: u })}
              label={t('Unit', 'الوحدة')}
              items={[
                { value: 'working_days', label: t('Working days', 'أيام عمل') },
                { value: 'hours', label: t('Hours', 'ساعات') },
              ]}
            />
          </div>
          <div className={field}>
            {t('Clock starts', 'يبدأ العدّ')}
            <Pick
              value={r.startEvent}
              onChange={(v) => set({ startEvent: v })}
              label={t('Clock starts', 'يبدأ العدّ')}
              items={events.map((e) => ({ value: e.id, label: L(e.label) }))}
            />
          </div>
          <div className={field}>
            {t('Clock stops', 'يتوقف العدّ')}
            <Pick
              value={r.endEvent}
              onChange={(v) => set({ endEvent: v })}
              label={t('Clock stops', 'يتوقف العدّ')}
              items={events.map((e) => ({ value: e.id, label: L(e.label) }))}
            />
          </div>
          <label className={field}>
            {t('Target', 'المستهدف')}
            <Input type="number" min={0} step="0.5" value={r.target} onChange={(e) => set({ target: Number(e.target.value) })} />
          </label>
          <label className={field}>
            {t('Amber from (% of target)', 'تحذير من (% من المستهدف)')}
            <Input type="number" min={1} max={100} value={r.warnPct} onChange={(e) => set({ warnPct: Number(e.target.value) })} />
          </label>
        </div>
        <p className="text-muted-foreground text-xs">
          {t('Odoo fields read: ', 'حقول Odoo المقروءة: ')}
          {events.find((e) => e.id === r.startEvent)?.odoo} → {events.find((e) => e.id === r.endEvent)?.odoo}
        </p>
        <fieldset className="flex flex-col gap-2 text-sm">
          <legend className="mb-1">{t('Environments (none ticked = all)', 'البيئات (بدون اختيار = الكل)')}</legend>
          <div className="flex flex-wrap gap-4">
            {ENVIRONMENTS.map((e) => (
              <label key={e.id} className="flex items-center gap-2">
                <Checkbox checked={r.envs.includes(e.id)} onCheckedChange={(v) => set({ envs: v ? [...r.envs, e.id] : r.envs.filter((x) => x !== e.id) })} />
                {L(e.name)}
              </label>
            ))}
          </div>
        </fieldset>
        {r.area === 'requests' && (
          <fieldset className="flex flex-col gap-2 text-sm">
            <legend className="mb-1">{t('Request types (none ticked = all)', 'أنواع الطلبات (بدون اختيار = الكل)')}</legend>
            <div className="flex flex-wrap gap-4">
              {REQUEST_TYPES.map((q) => (
                <label key={q.id} className="flex items-center gap-2">
                  <Checkbox
                    checked={r.requestTypes.includes(q.id)}
                    onCheckedChange={(v) => set({ requestTypes: v ? [...r.requestTypes, q.id] : r.requestTypes.filter((x) => x !== q.id) })}
                  />
                  {L(q.label)}
                </label>
              ))}
            </div>
          </fieldset>
        )}
        {issues.length > 0 && (
          <p role="alert" className="text-destructive text-sm">
            {issues.includes('name') && t('Give it a name. ', 'أدخل اسماً. ')}
            {issues.includes('events') && t('Start and stop must be different events. ', 'يجب أن يختلف حدث البدء عن حدث التوقف. ')}
            {issues.includes('target') && t('The target must be above zero. ', 'يجب أن يكون المستهدف أكبر من صفر. ')}
            {issues.includes('warn') && t('Amber must be between 1 and 100%.', 'التحذير بين 1 و100%.')}
          </p>
        )}
        <DialogFooter>
          <Button variant="outline" onClick={onCancel}>
            {t('Cancel', 'إلغاء')}
          </Button>
          <Button disabled={issues.length > 0} onClick={() => onSave(r)}>
            {t('Save', 'حفظ')}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
