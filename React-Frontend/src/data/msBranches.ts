import { useSyncExternalStore } from 'react'
import type { Bi, EnvId } from '../types'
import { sharedStorage } from '../api/sharedStorage'

/**
 * 30 Nov (owner): the branches and galleries a mystery shopper visit can target. The CX manager keeps this list in the portal
 * (Mystery shopper → Distribution), so the visit assignment carries its environment, branch and product without waiting on the CRM.
 * Back end: the versioned setting `ms_branches` (CX manager edits). Names below are sample data to confirm with the owner.
 */
export type MsBranchKind = 'gallery' | 'branch' | 'office' | 'line'

export interface MsBranch {
  id: string
  envId: EnvId
  name: Bi
  kind: MsBranchKind
  active: boolean
}

const b = (en: string, ar: string): Bi => ({ en, ar })

export const BRANCH_KIND_LABEL: Record<MsBranchKind, Bi> = {
  gallery: b('Gallery', 'معرض'),
  branch: b('Branch', 'فرع'),
  office: b('Office', 'مكتب'),
  line: b('Call or WhatsApp line', 'خط اتصال أو واتساب'),
}

export const DEFAULT_BRANCHES: MsBranch[] = [
  { id: 'br-dub-marina', envId: 'dub', name: b('Dubai Marina gallery', 'معرض دبي مارينا'), kind: 'gallery', active: true },
  { id: 'br-dub-bb', envId: 'dub', name: b('Business Bay office', 'مكتب الخليج التجاري'), kind: 'office', active: true },
  { id: 'br-auh-reem', envId: 'auh', name: b('Al Reem Island gallery', 'معرض جزيرة الريم'), kind: 'gallery', active: true },
  { id: 'br-auh-yas', envId: 'auh', name: b('Yas Island gallery', 'معرض جزيرة ياس'), kind: 'gallery', active: true },
  { id: 'br-auh-hq', envId: 'auh', name: b('Abu Dhabi head office', 'المكتب الرئيسي أبوظبي'), kind: 'branch', active: true },
  { id: 'br-ast-leasing', envId: 'ast', name: b('PSI Assets leasing office', 'مكتب التأجير PSI للأصول'), kind: 'office', active: true },
  { id: 'br-ai-line', envId: 'ai', name: b('PSI-AI sales line', 'خط مبيعات PSI-AI'), kind: 'line', active: true },
]

const KEY = 'psicx.msBranches'

function read(): MsBranch[] {
  try {
    const raw = sharedStorage.getItem(KEY)
    if (raw) {
      const v = JSON.parse(raw) as MsBranch[]
      if (Array.isArray(v)) return v
    }
  } catch {
    /* fall back to the defaults */
  }
  return DEFAULT_BRANCHES
}

let cache = read()
const listeners = new Set<() => void>()
function write(next: MsBranch[]) {
  cache = next
  try {
    sharedStorage.setItem(KEY, JSON.stringify(next))
  } catch {
    /* in memory only */
  }
  listeners.forEach((l) => l())
}
const subscribe = (l: () => void) => {
  listeners.add(l)
  return () => listeners.delete(l)
}

export function useMsBranches(): MsBranch[] {
  return useSyncExternalStore(subscribe, () => cache)
}

/** Read outside React. */
export const msBranches = () => cache

export const branchById = (id?: string) => (id ? cache.find((x) => x.id === id) : undefined)

/** Problems with a new branch: 'name' (no name in either language), 'env' (no environment), 'duplicate' (same name in the same environment). */
export function validateBranch(x: Pick<MsBranch, 'envId' | 'name'>, list: MsBranch[] = cache): string[] {
  const errs: string[] = []
  if (!x.name.en.trim() && !x.name.ar.trim()) errs.push('name')
  if (!x.envId) errs.push('env')
  const key = (n: Bi) => (n.en || n.ar).trim().toLowerCase()
  if (list.some((y) => y.envId === x.envId && key(y.name) === key(x.name))) errs.push('duplicate')
  return errs
}

export function addBranch(x: Omit<MsBranch, 'id' | 'active'>): MsBranch {
  const id = `br-${x.envId}-${Date.now().toString(36)}`
  const row: MsBranch = { ...x, id, active: true }
  write([...cache, row])
  return row
}

/** A branch already used by visits is never deleted, only switched off: old visits keep showing its name. */
export function setBranchActive(id: string, active: boolean) {
  write(cache.map((x) => (x.id === id ? { ...x, active } : x)))
}

/** Channels that are visited in person: the branch is required for them. */
export const IN_PERSON_CHANNELS = ['branch', 'viewing'] as const
export const needsBranch = (channel?: string) => !!channel && (IN_PERSON_CHANNELS as readonly string[]).includes(channel)

/** Problems with a visit's place: 'env', 'product', 'branch' (required for an in-person channel), 'branch_env' (branch in another environment). */
export function validateVisitPlace(v: { envId?: EnvId; product?: string; branchId?: string; channel?: string }, list: MsBranch[] = cache): string[] {
  const errs: string[] = []
  if (!v.envId) errs.push('env')
  if (!v.product) errs.push('product')
  if (needsBranch(v.channel) && !v.branchId) errs.push('branch')
  if (v.branchId) {
    const br = list.find((x) => x.id === v.branchId)
    if (!br || (v.envId && br.envId !== v.envId)) errs.push('branch_env')
  }
  return errs
}
