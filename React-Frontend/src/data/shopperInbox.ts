import type { Bi, InboxItem, RoleId, ShopperCase } from '../types'
import { caseDue, OWNER_ROLE_LABEL, type ShopperWorkflowConfig } from './shopperWorkflow'

const b = (en: string, ar: string): Bi => ({ en, ar })
const DAY = 86_400_000

export const SHOPPER_CATEGORY_LABEL: Record<string, Bi> = {
  greeting: b('Greeting', 'الاستقبال والترحيب'),
  needs_discovery: b('Needs discovery', 'اكتشاف الاحتياجات'),
  pricing_disclosure: b('Pricing disclosure', 'الإفصاح عن الأسعار'),
  handover_process: b('Handover process', 'عملية التسليم'),
  follow_up_commitment: b('Follow-up commitment', 'الالتزام بالمتابعة'),
}

export const shopperCategory = (c: string): Bi => SHOPPER_CATEGORY_LABEL[c] ?? b(c.replace(/_/g, ' '), c.replace(/_/g, ' '))

/** The owner role of a case, from the configuration (per environment). */
export const ownerRoleOf = (cfg: ShopperWorkflowConfig, c: ShopperCase) => cfg.ownerByEnv[c.envId] ?? 'envmgmt'

/** The owner's title for display: "PSI Assets environment manager", "Team leader". */
export function ownerLabel(cfg: ShopperWorkflowConfig, c: ShopperCase): Bi {
  const r = ownerRoleOf(cfg, c)
  const l = OWNER_ROLE_LABEL[r]
  return r === 'envmgmt' ? b(`${c.environment} environment manager`, `مدير بيئة ${c.environment}`) : l
}

/** Who decides on a case: the configured role, and for the environment manager only the one of that environment. */
export function isShopperOwner(role: RoleId, roleEnvironment: string | undefined, c: ShopperCase, cfg: ShopperWorkflowConfig): boolean {
  const owner = ownerRoleOf(cfg, c)
  if (role !== owner) return false
  return owner !== 'envmgmt' || !roleEnvironment || roleEnvironment === c.environment
}

/** The CX side: the CX manager and the CX team read every case; only the CX manager checks the evidence and closes. */
export const isCxSide = (role: RoleId) => role === 'cxmgr' || role === 'cxteam'

/** The case waits for the CX manager's check (only when the configuration asks for it). */
export const awaitingCxReview = (c: ShopperCase, cfg: ShopperWorkflowConfig) => cfg.cxReviewRequired && c.status === 'open'

/** The owner can work on it: checked by the CX manager, or the check is switched off. */
export const withOwner = (c: ShopperCase, cfg: ShopperWorkflowConfig) =>
  (c.status === 'owner_decision' || (!cfg.cxReviewRequired && c.status === 'open')) && c.actionsReady !== false

/** 30 Nov: still with the CX side (waiting for the review, or for its actions to be checked): the proposed actions can change. */
export const withCx = (c: ShopperCase, cfg: ShopperWorkflowConfig) => c.status === 'open' && !withOwner(c, cfg)

/** Every approved or modified action is done: the CX manager can close the case. */
export const readyToClose = (c: ShopperCase, cfg: ShopperWorkflowConfig) =>
  withOwner(c, cfg) && c.proposedActions.every((p) => p.decision !== 'pending' && (p.decision === 'rejected' || !!p.doneAt))

const daysTo = (iso: string | undefined, now: number) => (iso ? Math.ceil((new Date(iso).getTime() - now) / DAY) : null)

/**
 * 24 Nov (owner): "how do I decide on findings that are not in my inbox?" Inbox rows, all driven by the workflow configuration:
 * - CX manager: check the evidence; an approved action not marked done N days after its date (escalation); close the case.
 * - Owner: decide the proposed actions; mark done (with a reminder N days before the planned date).
 */
export function shopperInboxItems(
  role: RoleId,
  roleEnvironment: string | undefined,
  cases: ShopperCase[],
  cfg: ShopperWorkflowConfig,
  now: number = Date.now(),
): InboxItem[] {
  const out: InboxItem[] = []
  for (const c of cases) {
    if (c.status === 'closed') continue
    const cat = shopperCategory(c.category)
    const where = c.environment
    const due = caseDue(cfg, c.openedAt, c.severity)
    const prio = (c.severity === 'critical' ? 2 : 1) as 0 | 1 | 2
    const approved = c.proposedActions.filter((p) => (p.decision === 'confirmed' || p.decision === 'modified') && !p.doneAt)
    // the owner marks done what the owner delivers; a training sent to L&D is L&D's to mark
    // an HR referral is the HR officer's to mark (29 Nov)
    const toDo = approved.filter((p) => p.deliveredBy !== 'ld' && !p.hr)
    // 30 Nov: with the CX manager's review switched off, the CX side still checks the actions of a case a visit opened
    if ((role === 'cxmgr' || role === 'cxteam') && !cfg.cxReviewRequired && c.status === 'open' && c.actionsReady === false) {
      out.push({
        id: `shopper:actions:${c.id}`,
        kind: 'approve',
        text: b(
          `Mystery shopper: check the proposed actions, then send to the owner · ${cat.en} · ${where} (${c.visitScorePct}%)`,
          `التسوق السري: راجع الإجراءات المقترحة ثم أرسلها للمالك · ${cat.ar} · ${where} (${c.visitScorePct}%)`,
        ),
        daysLeft: daysTo(due.respondDueAt, now),
        unit: 'd',
        who: b('CX team, then the owner', 'فريق CX ثم المالك'),
        priority: prio,
        target: `/settings/mystery-shopper?tab=cases&case=${c.id}`,
        critical: c.severity === 'critical',
      })
      continue
    }
    if (role === 'cxmgr') {
      if (awaitingCxReview(c, cfg) && !c.cxReview?.returned) {
        out.push({
          id: `shopper:review:${c.id}`,
          kind: 'approve',
          text: b(
            `Mystery shopper: check the evidence · ${cat.en} · ${where} (${c.visitScorePct}%)`,
            `التسوق السري: تحقق من الأدلة · ${cat.ar} · ${where} (${c.visitScorePct}%)`,
          ),
          daysLeft: daysTo(due.respondDueAt, now),
          unit: 'd',
          who: b('CX manager, then the owner', 'مدير CX ثم المالك'),
          priority: prio,
          target: `/settings/mystery-shopper?tab=cases&case=${c.id}`,
          critical: c.severity === 'critical',
        })
      } else if (readyToClose(c, cfg)) {
        out.push({
          id: `shopper:close:${c.id}`,
          kind: 'verify',
          text: b(
            `Mystery shopper: every action is done, close the case · ${cat.en} · ${where}`,
            `التسوق السري: كل الإجراءات نُفذت، أغلق الحالة · ${cat.ar} · ${where}`,
          ),
          daysLeft: daysTo(due.resolveDueAt, now),
          unit: 'd',
          who: ownerLabel(cfg, c),
          priority: 1,
          target: `/settings/mystery-shopper?tab=cases&case=${c.id}`,
        })
      } else {
        const late = approved.filter((p) => {
          const d = p.ld?.date ?? p.plannedFor
          return !!d && now - new Date(d).getTime() > cfg.escalateAfterDays * DAY
        })
        if (late.length) {
          out.push({
            id: `shopper:late:${c.id}`,
            kind: 'verify',
            text: b(
              `Mystery shopper: ${late.length} approved action${late.length === 1 ? '' : 's'} not marked done ${cfg.escalateAfterDays}+ days after the date · ${cat.en} · ${where}`,
              `التسوق السري: ${late.length} من الإجراءات المعتمدة لم تُعلَّم كمنجزة بعد ${cfg.escalateAfterDays} أيام من موعدها · ${cat.ar} · ${where}`,
            ),
            daysLeft: daysTo(late[0].plannedFor, now),
            unit: 'd',
            who: ownerLabel(cfg, c),
            priority: 2,
            target: `/settings/mystery-shopper?tab=cases&case=${c.id}`,
          })
        }
      }
      continue
    }
    // 24 Nov (owner): Learning & Development gets the trainings the owner sent to it, with the approvals
    if (role === 'ld') {
      for (const p of c.proposedActions) {
        if (p.deliveredBy !== 'ld' || !p.ld || p.ld.status === 'done') continue
        const planned = p.ld.status === 'scheduled'
        out.push({
          id: `shopper:ld:${c.id}:${p.n}`,
          kind: planned ? 'do' : 'approve',
          text: planned
            ? b(
                `Mystery shopper training: mark done when it happens · ${cat.en} · ${where}`,
                `تدريب التسوق السري: علّم كمنجز عند التنفيذ · ${cat.ar} · ${where}`,
              )
            : b(`Mystery shopper training to plan · ${cat.en} · ${where}`, `تدريب من التسوق السري للتخطيط · ${cat.ar} · ${where}`),
          daysLeft: daysTo(planned ? p.ld.date : p.plannedFor, now),
          unit: 'd',
          who: b(
            `Approved by the CX manager and the ${where} ${OWNER_ROLE_LABEL[ownerRoleOf(cfg, c)].en.toLowerCase()}`,
            `اعتمده مدير CX و${OWNER_ROLE_LABEL[ownerRoleOf(cfg, c)].ar} في ${where}`,
          ),
          priority: c.severity === 'critical' ? 2 : 1,
          target: `/actions/shopper-cases?case=${c.id}`,
        })
      }
      continue
    }
    // 29 Nov (owner): the HR officer gets the HR referrals the owner approved, with who approved and when
    if (role === 'hrofficer') {
      for (const p of c.proposedActions) {
        if (!p.hr || p.hr.status === 'done') continue
        out.push({
          id: `shopper:hr:${c.id}:${p.n}`,
          kind: 'do',
          text: b(
            `HR referral from a mystery shopper visit: review, act, and mark done · ${cat.en} · ${where}`,
            `إحالة للموارد البشرية من زيارة تسوق سري: راجع ونفّذ وعلّم كمنجز · ${cat.ar} · ${where}`,
          ),
          daysLeft: daysTo(due.resolveDueAt, now),
          unit: 'd',
          who: b(
            `Referred by the ${where} ${OWNER_ROLE_LABEL[ownerRoleOf(cfg, c)].en.toLowerCase()}`,
            `أحاله ${OWNER_ROLE_LABEL[ownerRoleOf(cfg, c)].ar} في ${where}`,
          ),
          priority: c.severity === 'critical' ? 2 : 1,
          target: `/actions/shopper-cases?case=${c.id}`,
          critical: c.severity === 'critical',
        })
      }
      continue
    }
    if (!isShopperOwner(role, roleEnvironment, c, cfg) || !withOwner(c, cfg)) continue
    const pending = c.proposedActions.filter((p) => p.decision === 'pending').length
    if (pending) {
      out.push({
        id: `shopper:decide:${c.id}`,
        kind: 'approve',
        text: b(
          `Mystery shopper: decide ${pending} proposed action${pending === 1 ? '' : 's'} · ${cat.en} (${c.visitScorePct}%)`,
          `التسوق السري: قرّر ${pending} من الإجراءات المقترحة · ${cat.ar} (${c.visitScorePct}%)`,
        ),
        daysLeft: daysTo(due.resolveDueAt, now),
        unit: 'd',
        who: cfg.cxReviewRequired ? b('Checked by the CX manager', 'تحقق منها مدير CX') : null,
        priority: prio,
        target: `/actions/shopper-cases?case=${c.id}`,
        critical: c.severity === 'critical',
      })
    } else if (toDo.length) {
      const next = toDo
        .map((p) => p.plannedFor)
        .filter((d): d is string => !!d)
        .sort()[0]
      const left = daysTo(next, now)
      out.push({
        id: `shopper:done:${c.id}`,
        kind: 'do',
        text: b(`Mystery shopper: mark done when it happens (${toDo.length}) · ${cat.en}`, `التسوق السري: علّم كمنجز عند التنفيذ (${toDo.length}) · ${cat.ar}`),
        daysLeft: left,
        unit: 'd',
        who: b('You', 'أنت'),
        // the reminder: inside N days of the planned date it is flagged
        priority: left !== null && left <= cfg.remindBeforeDays ? 2 : 1,
        target: `/actions/shopper-cases?case=${c.id}`,
      })
    }
  }
  return out
}
