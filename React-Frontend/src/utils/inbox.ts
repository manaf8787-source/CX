import { environmentById } from '../data/environments'
import type { AiInterviewCampaign, Bi, CallAssignment, CorrectiveAction, DayChipState, DetractorCallItem, InboxItem, Investigation, Pattern, Person, RoleId } from '../types'
import { canAccessPath, canOpenPage } from '../auth/access'
import { DEFAULT_RULES_BAG, calendarFromRules, type RulesBag } from './ruleValues'
import { ownerTitle } from '../data/ownerTitles'
import { campaignAuditInboxItems } from './campaignAudit'
import { caId, invId } from './trace'
import { calendarDaysLeft, nextWeekday, startOfDay, toDayKey, workingDaysBetween } from './workingDays'

/**
 * My inbox (v40 F20): everything that is on a role, ordered by urgency, each with a day counter.
 * Pure function over the registers, so the Home card ("Your work today") and the inbox page
 * read exactly the same list.
 */

/** Short copy of the inbox page (v40 S7). */
export const INBOX_COPY = {
  title: { en: 'My inbox', ar: 'صندوقي' } as Bi,
  intro: {
    en: 'Everything that is on you, ordered by urgency. Each row says how many days are left and opens the record; nothing here is a notification you can lose.',
    ar: 'كل ما هو عليك، مرتباً بالأهمية. كل سطر يقول كم يوماً متبقياً ويفتح السجل؛ لا شيء هنا إشعار يضيع.',
  } as Bi,
  columns: { due: { en: 'Due', ar: 'المهلة' } as Bi, what: { en: 'What', ar: 'ماذا' } as Bi, with: { en: 'With', ar: 'مع' } as Bi },
  empty: { en: 'Nothing on you today.', ar: 'لا شيء عليك اليوم.' } as Bi,
  open: { en: 'Open', ar: 'افتح' } as Bi,
  footer: (approveDays: number, verifyDays: number): Bi => ({
    en: `Approval window: ${approveDays} working days. Verification at ${verifyDays} days. Changed under Settings → Rules as configuration.`,
    ar: `نافذة الاعتماد: ${approveDays} أيام عمل. التحقق عند ${verifyDays} يوماً. تُغيَّر في الإعدادات ← القواعد كإعدادات.`,
  }),
}

/** "Your work today" card on Home (v40 S1). */
export const WORK_TODAY_COPY = {
  title: { en: 'Your work today', ar: 'شغلك اليوم' } as Bi,
  hint: (n: number, urgent: number): Bi => ({
    en: `${n} items on you, ${urgent} urgent. Each has a day count.`,
    ar: `${n} بنداً عليك، ${urgent} عاجلة. لكل بند عدّاد أيام.`,
  }),
  button: { en: 'Open my inbox', ar: 'افتح صندوقي' } as Bi,
}

// --- Day chip -----------------------------------------------------------------

/** More than this many days late reads "overdue" instead of a count. */
export const OVERDUE_AFTER_DAYS = 30

/** State of the day chip: overdue (crit), late (crit), today, soon (warn, one day or less), ok (neutral), none (no date). */
export function dayChipState(daysLeft: number | null): DayChipState {
  if (daysLeft === null) return 'none'
  if (daysLeft < -OVERDUE_AFTER_DAYS) return 'overdue'
  if (daysLeft < 0) return 'late'
  if (daysLeft === 0) return 'today'
  if (daysLeft <= 1) return 'soon'
  return 'ok'
}

/**
 * A counted number of days with the right grammar. English: "1 day" / "5 days", "1 working day" / "5 working days".
 * Arabic: singular with "one" (يوم واحد), dual (يومان, accusative يومين), plural for 3 to 10 (أيام), singular accusative from 11
 * (يوماً; working days: يوم عمل). `late` selects the genitive/accusative dual (after "تأخير"), `left` the nominative (after "متبقٍ").
 */
export function daysPhrase(n: number, unit: 'wd' | 'd', caseOf: 'nominative' | 'oblique' = 'nominative'): Bi {
  const wd = unit === 'wd'
  const en = wd ? `${n} working ${n === 1 ? 'day' : 'days'}` : `${n} ${n === 1 ? 'day' : 'days'}`
  let ar: string
  if (n === 1) ar = wd ? 'يوم عمل واحد' : 'يوم واحد'
  else if (n === 2) ar = wd ? (caseOf === 'nominative' ? 'يوما عمل' : 'يومي عمل') : caseOf === 'nominative' ? 'يومان' : 'يومين'
  else if (n <= 10) ar = wd ? `${n} أيام عمل` : `${n} أيام`
  else ar = wd ? `${n} يوم عمل` : `${n} يوماً`
  return { en, ar }
}

/**
 * The chip text (v40 S7): "overdue", "{n} working days late" / "{n} days late", "today", "{n} working days left" / "{n} days left".
 * A count of one is singular ("1 day left"), and Arabic agrees: متبقٍ يوم واحد / يومان / 3 أيام / 12 يوماً.
 */
export function dayChipLabel(daysLeft: number | null, unit: 'wd' | 'd'): Bi | null {
  switch (dayChipState(daysLeft)) {
    case 'none':
      return null
    case 'overdue':
      return { en: 'overdue', ar: 'متأخر' }
    case 'today':
      return { en: 'today', ar: 'اليوم' }
    case 'late': {
      const p = daysPhrase(Math.abs(daysLeft as number), unit, 'oblique')
      return { en: `${p.en} late`, ar: `تأخير ${p.ar}` }
    }
    default: {
      const p = daysPhrase(daysLeft as number, unit, 'nominative')
      return { en: `${p.en} left`, ar: `متبقٍ ${p.ar}` }
    }
  }
}

// --- Building the list -----------------------------------------------------------

export interface InboxInput {
  role: RoleId
  today: Date
  rules?: RulesBag
  /** The role's own environment (short English label), set for environment management only. */
  roleEnvironment?: string
  fixes: readonly CorrectiveAction[]
  patterns: readonly Pattern[]
  loopItems: readonly DetractorCallItem[]
  /** 30 Nov: who calls whom (data/callAssignments.ts), by close-the-loop row id. */
  callAssignments?: Readonly<Record<string, CallAssignment>>
  /** The signed-in person: a CX team member sees only the close-the-loop rows given to them. */
  userId?: string
  investigations: readonly Investigation[]
  campaigns: readonly AiInterviewCampaign[]
  persons: readonly Person[]
  /** Weekly sample: outputs read so far this week, of 50. */
  sampleRead?: number
  sampleSize?: number
  /** Thursday of the sample, 'YYYY-MM-DD'; computed from `today` when absent. */
  sampleDue?: string
  /** Campaign audit (v42.1 F33), for the Internal Audit and Marketing Lead: campaigns waiting for its clearance and finished ones to audit. */
  campaignAudit?: { waiting: number; finished: number }
}

/**
 * Fixes a role may see: L&D sees only the training-gap kind (KB §15); environment management only its own
 * environment's patterns (KB §2); everyone with the Actions page sees the rest; roles without it see none.
 */
export function visibleFixes(fixes: readonly CorrectiveAction[], patterns: readonly Pattern[], role: RoleId, roleEnvironment?: string): CorrectiveAction[] {
  if (!canOpenPage(role, '/actions')) return []
  let list = [...fixes]
  if (role === 'ld') list = list.filter((f) => f.kind === 'training_gap')
  if (role === 'envmgmt' && roleEnvironment)
    // a fix that carries its own environment is that environment's; otherwise its pattern's team decides
    list = list.filter((f) =>
      f.envId
        ? `${environmentById(f.envId).short} team`.startsWith(roleEnvironment)
        : patterns.find((p) => p.id === f.patternId)?.team.startsWith(roleEnvironment),
    )
  return list
}

const clip = (s: string, n: number) => (s.length > n ? `${s.slice(0, n - 1)}…` : s)

export function buildInbox(input: InboxInput): InboxItem[] {
  const rules = input.rules ?? DEFAULT_RULES_BAG
  const cal = calendarFromRules(rules)
  const today = startOfDay(input.today)
  const items: InboxItem[] = []
  const role = input.role

  // Fixes: approve, do, verify (fix visibility rules).
  for (const f of visibleFixes(input.fixes, input.patterns, role, input.roleEnvironment)) {
    const title = f.title.en
    const owner = ownerTitle(f.owner)
    const target = `/actions/corrective?fix=${caId(f.id)}`
    if (f.status === 'proposed') {
      const left = rules.approveDays - workingDaysBetween(f.proposedAt, today, cal)
      items.push({
        id: `approve:${f.id}`,
        kind: 'approve',
        text: { en: `Approve, change, reject or investigate: ${clip(f.title.en, 80)}`, ar: `اعتمد أو عدّل أو ارفض أو حقّق: ${clip(f.title.ar, 80)}` },
        daysLeft: left,
        unit: 'wd',
        who: owner,
        priority: left <= 1 ? 2 : 1,
        target,
      })
    } else if (f.status === 'approved' || f.status === 'in_progress') {
      const left = calendarDaysLeft(f.dueDate, today)
      items.push({
        id: `do:${f.id}`,
        kind: 'do',
        text: { en: `Do the fix and mark it done: ${title}`, ar: `نفّذ الحل وعلّمه منجزاً: ${f.title.ar}` },
        daysLeft: left,
        unit: 'd',
        who: owner,
        priority: left < 0 ? 2 : left <= 3 ? 1 : 0,
        target,
      })
    } else if (f.status === 'verification') {
      const day = toDayKey(f.verificationDueAt)
      items.push({
        id: `verify:${f.id}`,
        kind: 'verify',
        text: { en: `${rules.verifyDays}-day check runs on ${day}`, ar: `فحص الـ${rules.verifyDays} يوماً يجري في ${day}` },
        daysLeft: calendarDaysLeft(f.verificationDueAt, today),
        unit: 'd',
        who: { en: 'Agent 6', ar: 'الوكيل 6' },
        priority: 0,
        target,
      })
    }
  }

  // Close the loop and investigations: CX only. A DNCR person is never callable, so never listed.
  // 30 Nov (owner): a CX team member sees only the calls given to them; a call given to nobody waits with the CX manager, who also gets
  // one alert row for them. A row an AI campaign is still calling is the manager's to follow, as before.
  if (canAccessPath(role, '/close-the-loop') && (role === 'cxmgr' || role === 'cxteam')) {
    const person = (id: string) => input.persons.find((p) => p.id === id)
    const given = input.callAssignments ?? {}
    let unassigned = 0
    let unassignedCritical = false
    for (const l of input.loopItems) {
      if (l.status === 'done' || l.outcome) continue
      const p = person(l.personId)
      if (p?.consent.dncr) continue
      const withAi = l.channel === 'ai_campaign' && l.status !== 'needs_human'
      const a = given[l.id]
      if (role === 'cxteam' && (withAi || !a || a.userId !== input.userId)) continue
      if (role === 'cxmgr' && !withAi && a) continue
      if (role === 'cxmgr' && !withAi) {
        unassigned++
        unassignedCritical ||= l.severity === 'critical'
      }
      const critical = l.severity === 'critical'
      const due = l.nextAttemptOn ?? l.dueOn
      const left = due ? workingDaysBetween(today, due, cal) : null
      const campaign = input.campaigns.find((c) => c.memberIds.includes(l.id))
      const name = p?.name ?? l.personId
      const reason = `${(l.instrument ?? 'nps').toUpperCase()} ${l.firstScore}`
      const again = role === 'cxteam' && a?.askedAgain
      items.push({
        id: `call:${l.id}`,
        kind: 'call',
        text:
          role === 'cxmgr' && !withAi
            ? { en: `${critical ? 'Critical · ' : ''}Give to a CX team member: ${name} · ${reason}`, ar: `${critical ? 'حرج · ' : ''}أسندها لموظف في الفريق: ${name} · ${reason}` }
            : again
              ? { en: `${critical ? 'Critical · ' : ''}Call ${name} again (asked by the CX manager) · ${reason}`, ar: `${critical ? 'حرج · ' : ''}اتصل بـ ${name} مرة أخرى (بطلب من المدير) · ${reason}` }
              : { en: `${critical ? 'Critical · ' : ''}Call ${name} · ${reason}`, ar: `${critical ? 'حرج · ' : ''}اتصل بـ ${name} · ${reason}` },
        daysLeft: left,
        unit: 'wd',
        who:
          withAi && campaign
            ? { en: `AI campaign ${campaign.id}`, ar: `حملة AI ${campaign.id}` }
            : role === 'cxmgr'
              ? { en: 'Not assigned', ar: 'غير مُسندة' }
              : { en: 'You', ar: 'أنت' },
        priority: critical || again ? 2 : left !== null && left < 0 ? 1 : 0,
        target: `/close-the-loop?item=${l.id}`,
        critical,
      })
    }
    if (role === 'cxmgr' && unassigned > 0)
      items.push({
        id: 'calls-unassigned',
        kind: 'call',
        text: {
          en: `You have ${unassigned} close-the-loop call${unassigned === 1 ? '' : 's'} not given to anyone`,
          ar: `لديك ${unassigned} من مكالمات إغلاق الحلقة غير مُسندة لأحد`,
        },
        daysLeft: null,
        unit: 'wd',
        who: { en: 'Not assigned', ar: 'غير مُسندة' },
        priority: 2,
        target: '/close-the-loop',
        critical: unassignedCritical,
      })
  }
  if (canAccessPath(role, '/actions/investigations') && (role === 'cxmgr' || role === 'cxteam')) {
    for (const inv of input.investigations) {
      if (inv.status === 'returned') continue
      const id = invId(inv.id)
      const interviews = inv.kind === 'customer_interviews'
      items.push({
        id: `inv:${inv.id}`,
        kind: 'inv',
        text: interviews
          ? {
              en: `Investigation open: ${id} · ${inv.doneCount ?? 0}/${inv.requestedCount ?? 0} interviews`,
              ar: `تحقيق مفتوح: ${id} · ${inv.doneCount ?? 0}/${inv.requestedCount ?? 0} مقابلات`,
            }
          : { en: `Investigation open: ${id} · shopper check`, ar: `تحقيق مفتوح: ${id} · فحص متسوق` },
        daysLeft: null,
        unit: 'd',
        who: { en: 'Agent 8', ar: 'الوكيل 8' },
        priority: 0,
        target: `/actions/investigations?inv=${id}`,
      })
    }
  }

  // Weekly sample: Internal Audit only.
  if (role === 'auditmkt') {
    const size = input.sampleSize ?? 50
    const read = input.sampleRead ?? 0
    const due = input.sampleDue ?? nextWeekday(today, 4)
    items.push({
      id: 'sample:week',
      kind: 'sample',
      text: { en: `Weekly sample: ${size} outputs to read, ${read} read`, ar: `العينة الأسبوعية: ${size} مخرجاً للقراءة، قُرئ ${read}` },
      daysLeft: calendarDaysLeft(due, today),
      unit: 'd',
      who: null,
      priority: 1,
      target: '/settings/weekly-sample',
    })
  }

  // Campaign audit: "Clear or send back" (urgent, 2 working days) and "Audit after the run", Internal Audit only (v42.1 F33).
  items.push(...campaignAuditInboxItems(role, input.campaignAudit))

  return items.sort(
    (a, b) => b.priority - a.priority || (a.daysLeft ?? Number.POSITIVE_INFINITY) - (b.daysLeft ?? Number.POSITIVE_INFINITY) || a.id.localeCompare(b.id),
  )
}

/** The numbers of the "Your work today" hint: items on the role and how many are urgent (priority 1 or more). */
export function workTodayStats(items: readonly InboxItem[]): { total: number; urgent: number } {
  return { total: items.length, urgent: items.filter((i) => i.priority >= 1).length }
}
