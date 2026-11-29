import { useSyncExternalStore } from 'react'
import type { Bi, RoleId } from '../types'
import { apiEnabled } from '../api/config'
import { api } from '../api/client'
import { boot } from '../api/collections'

/**
 * The audit log (owner's request, 19 Nov): for every user, which pages they opened and what they did, with the date, day and time.
 * Read on the super admin's "Audit log" page. Prototype: kept in this browser's localStorage, newest first, capped at `CAP` entries.
 * In the real platform every entry goes to the server, and nothing in it can be edited or deleted.
 */
export type AuditKind =
  | 'sign_in'
  | 'sign_out'
  | 'invite_accepted'
  | 'page_opened'
  | 'user_invited'
  | 'user_reinvited'
  | 'user_role_changed'
  | 'user_deactivated'
  | 'user_reactivated'
  | 'invite_withdrawn'
  | 'users_reset'
  | 'export_granted'
  | 'export_revoked'
  | 'data_exported'
  | 'action'
  // 29 Nov: HR performance (backend AuditKind HrSlaRuleAdded, HrSlaRuleEdited, HrSlaRuleSwitched, HrPersonaThresholdsChanged)
  | 'hr_sla_rule_added'
  | 'hr_sla_rule_edited'
  | 'hr_sla_rule_switched'
  | 'hr_persona_thresholds_changed'
  // 29 Nov: PropX integration (backend AuditKind PropxSurveySent, PropxSurveySkipped, PropxSuppressionChanged, PropxAlertCreated)
  | 'propx_survey_sent'
  | 'propx_survey_skipped'
  | 'propx_suppression_changed'
  | 'propx_alert_created'
  // 29 Nov: survey contact rules (backend ContactPolicyChanged) and HR employee surveys
  | 'contact_policy_changed'
  | 'hr_survey_launched'
  | 'hr_survey_closed'
  | 'hr_survey_copied'

export interface AuditEntry {
  id: string
  /** ISO timestamp. */
  at: string
  userId: string
  email: string
  roleId: RoleId
  kind: AuditKind
  /** What exactly: a page title, the invited email, the decision taken. Bilingual so the page reads in either language. */
  detail: Bi
  /** The URL path where it happened. */
  path: string
}

export const AUDIT_KIND_LABEL: Record<AuditKind, Bi> = {
  sign_in: { en: 'Signed in', ar: 'سجّل الدخول' },
  sign_out: { en: 'Signed out', ar: 'سجّل الخروج' },
  invite_accepted: { en: 'Accepted invitation', ar: 'قبل الدعوة' },
  page_opened: { en: 'Opened a page', ar: 'فتح صفحة' },
  user_invited: { en: 'Invited a user', ar: 'دعا مستخدماً' },
  user_reinvited: { en: 'Re-invited a user', ar: 'أعاد دعوة مستخدم' },
  user_role_changed: { en: 'Changed a role', ar: 'غيّر دوراً' },
  user_deactivated: { en: 'Deactivated a user', ar: 'أوقف مستخدماً' },
  user_reactivated: { en: 'Reactivated a user', ar: 'أعاد تفعيل مستخدم' },
  invite_withdrawn: { en: 'Withdrew an invitation', ar: 'سحب دعوة' },
  users_reset: { en: 'Reset the sample users', ar: 'أعاد المستخدمين النموذجيين' },
  export_granted: { en: 'Gave export permission', ar: 'منح صلاحية التصدير' },
  export_revoked: { en: 'Removed export permission', ar: 'سحب صلاحية التصدير' },
  data_exported: { en: 'Exported data', ar: 'صدّر بيانات' },
  action: { en: 'Took an action', ar: 'نفّذ إجراءً' },
  hr_sla_rule_added: { en: 'Added an HR SLA', ar: 'أضاف اتفاقية خدمة للموارد البشرية' },
  hr_sla_rule_edited: { en: 'Changed an HR SLA', ar: 'عدّل اتفاقية خدمة للموارد البشرية' },
  hr_sla_rule_switched: { en: 'Switched an HR SLA on or off', ar: 'فعّل أو أوقف اتفاقية خدمة للموارد البشرية' },
  hr_persona_thresholds_changed: { en: 'Changed the employee persona thresholds', ar: 'عدّل حدود أنماط الموظفين' },
  propx_survey_sent: { en: 'PropX survey sent', ar: 'أُرسل استبيان PropX' },
  propx_survey_skipped: { en: 'PropX survey skipped', ar: 'تُخطّي استبيان PropX' },
  propx_suppression_changed: { en: 'PropX survey suppression changed', ar: 'تغيّر إيقاف استبيانات PropX' },
  propx_alert_created: { en: 'PropX alert created', ar: 'أُنشئ تنبيه PropX' },
  contact_policy_changed: { en: 'Changed the survey contact rules', ar: 'عدّل قواعد التواصل للاستبيانات' },
  hr_survey_launched: { en: 'Launched an employee survey', ar: 'أطلق استبيان موظفين' },
  hr_survey_closed: { en: 'Closed an employee survey', ar: 'أغلق استبيان موظفين' },
  hr_survey_copied: { en: 'Copied an employee survey', ar: 'نسخ استبيان موظفين' },
}

const STORAGE_KEY = 'psicx.audit'
const CAP = 3000

let entries: AuditEntry[] = read()
const listeners = new Set<() => void>()

function read(): AuditEntry[] {
  // with the backend on, the log is the server's (the Super admin's copy was loaded when the portal opened)
  if (apiEnabled) return boot.audit
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (raw) {
      const parsed = JSON.parse(raw) as AuditEntry[]
      if (Array.isArray(parsed)) return parsed
    }
  } catch {
    /* storage unavailable: the log lasts until reload */
  }
  return []
}

function write(next: AuditEntry[]) {
  entries = next
  if (apiEnabled) {
    listeners.forEach((l) => l())
    return
  }
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
  } catch {
    /* ignore */
  }
  listeners.forEach((l) => l())
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export interface Actor {
  userId: string
  email: string
  roleId: RoleId
}

/** Appends one entry (newest first). Called by the sign-in, the page-view hook and the admin page. */
export function audit(actor: Actor, kind: AuditKind, detail: Bi, path: string = typeof window !== 'undefined' ? window.location.pathname : '') {
  // the same person, event and page within two seconds is one event (React's development double effect, a re-render, a double click)
  const last = entries[0]
  if (
    last &&
    last.userId === actor.userId &&
    last.kind === kind &&
    last.path === path &&
    last.detail.en === detail.en &&
    Date.now() - new Date(last.at).getTime() < 2000
  )
    return
  const entry: AuditEntry = {
    id: `a-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`,
    at: new Date().toISOString(),
    userId: actor.userId,
    email: actor.email,
    roleId: actor.roleId,
    kind,
    detail,
    path,
  }
  write([entry, ...entries].slice(0, CAP))
  // With the backend on, the server writes its own entries (sign-in, sign-out, users, every save). The browser reports only what the
  // server cannot see: a page opened, an export built on the page.
  if (apiEnabled && boot.signedIn) {
    if (kind === 'page_opened') void api.post('/audit/page-opened', { detail, path }).catch(() => undefined)
    if (kind === 'data_exported') void api.post('/audit/exported', { detail, path }).catch(() => undefined)
  }
}

/**
 * 29 Nov (owner): one step of a workflow (a mystery shopper case checked, decided, referred to HR, escalated, marked done, closed;
 * evidence opened), written to the Super admin's audit log. With the backend on, the server stamps who and when; without it, the
 * signed-in person of this browser.
 */
export function auditStep(detail: Bi, path: string) {
  if (apiEnabled) {
    if (boot.signedIn) void api.post('/audit/action', { detail, path }).catch(() => undefined)
    return
  }
  try {
    const s = JSON.parse(localStorage.getItem('psicx.session') ?? 'null') as { userId: string; email: string } | null
    const roleId = (localStorage.getItem('psicx.role') as RoleId | null) ?? 'cxmgr'
    if (s) audit({ userId: s.userId, email: s.email, roleId }, 'action', detail, path)
  } catch {
    /* storage unavailable */
  }
}

export function listAudit(): AuditEntry[] {
  return entries
}

/** The super admin's "Clear log" (prototype only: a real log is never cleared). */
export function clearAudit() {
  if (apiEnabled) return // the server's log is never cleared
  write([])
}

export function useAuditLog(): AuditEntry[] {
  return useSyncExternalStore(subscribe, listAudit, listAudit)
}
