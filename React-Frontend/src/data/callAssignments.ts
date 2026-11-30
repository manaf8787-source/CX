import { useSyncExternalStore } from 'react'
import { apiEnabled } from '../api/config'
import { boot } from '../api/collections'
import { api } from '../api/client'
import type { CallAssignment, DetractorCallItem } from '../types'

export type { CallAssignment } from '../types'

/**
 * Who calls whom on the Close-the-loop list (owner's request, 22 Nov): the CX manager gives each case to a CX team member, the team
 * member makes the call, the manager can ask for another call.
 *
 * 30 Nov: with the backend on, the assignment is a field of the row on the server, which checks who may give or take a row (the CX
 * manager gives, a team member takes an unassigned one for themselves), refuses someone who left or is on leave, logs every step, and
 * lets only the person given the row record the call. Each change waits for the server's answer and rejects with its message.
 * Without the backend (the demo), assignments stay in this browser's localStorage by case id, as before.
 */

const KEY = 'psicx.callAssignments'
let map: Record<string, CallAssignment> = apiEnabled ? {} : read()
let fromServer = false
const listeners = new Set<() => void>()

function read(): Record<string, CallAssignment> {
  try {
    const raw = localStorage.getItem(KEY)
    if (raw) {
      const parsed = JSON.parse(raw)
      if (parsed && typeof parsed === 'object') return parsed as Record<string, CallAssignment>
    }
  } catch {
    /* storage unavailable: assignments last until reload */
  }
  return {}
}

/** With the backend on, the map is read from the rows the app loaded at sign-in (once), then kept in step with each answer. */
function current(): Record<string, CallAssignment> {
  if (apiEnabled && !fromServer && boot.signedIn) {
    fromServer = true
    map = Object.fromEntries(boot.closeLoop.filter((i) => i.assignment).map((i) => [i.id, i.assignment as CallAssignment]))
  }
  return map
}

function write(next: Record<string, CallAssignment>) {
  map = next
  if (!apiEnabled)
    try {
      localStorage.setItem(KEY, JSON.stringify(next))
    } catch {
      /* ignore */
    }
  listeners.forEach((l) => l())
}

function subscribe(l: () => void) {
  listeners.add(l)
  return () => listeners.delete(l)
}

/** Puts the server's rows into the map and into the loaded list, so every page reads the same assignment. */
function keep(rows: DetractorCallItem[]) {
  const next = { ...current() }
  for (const row of rows) {
    if (row.assignment) next[row.id] = stripNulls(row.assignment)
    else delete next[row.id]
    const loaded = boot.closeLoop.find((i) => i.id === row.id)
    if (loaded) loaded.assignment = row.assignment ? stripNulls(row.assignment) : undefined
  }
  write(next)
}

const stripNulls = (a: CallAssignment): CallAssignment =>
  Object.fromEntries(Object.entries(a).filter(([, v]) => v !== null && v !== undefined)) as unknown as CallAssignment

/** Gives the case to a person (the manager), takes it (a team member, for themselves), or asks the holder to call again. */
export async function assignCall(itemId: string, userId: string, byUserId: string, opts: { askedAgain?: boolean; note?: string } = {}): Promise<void> {
  if (!apiEnabled) {
    write({ ...current(), [itemId]: { userId, at: new Date().toISOString(), byUserId, ...opts } })
    return
  }
  const row = opts.askedAgain
    ? await api.post<DetractorCallItem>(`/close-the-loop/${encodeURIComponent(itemId)}/ask-again`, { note: opts.note ?? null })
    : await api.post<DetractorCallItem>(`/close-the-loop/${encodeURIComponent(itemId)}/assign`, { userId, note: opts.note ?? null })
  keep([row])
}

/** The manager takes the case back to the pool. */
export async function unassignCall(itemId: string): Promise<void> {
  if (!apiEnabled) {
    const next = { ...current() }
    delete next[itemId]
    write(next)
    return
  }
  keep([await api.post<DetractorCallItem>(`/close-the-loop/${encodeURIComponent(itemId)}/unassign`, {})])
}

/** The "asked to call again" flag clears when the team member makes the next attempt (with the backend on, the server clears it then too). */
export function clearAskedAgain(itemId: string) {
  const a = current()[itemId]
  if (a?.askedAgain) write({ ...current(), [itemId]: { ...a, askedAgain: false } })
}

export function useCallAssignments(): Record<string, CallAssignment> {
  return useSyncExternalStore(subscribe, current, current)
}

/**
 * Moves cases from one person to others, round robin (the manager's "Move to…" on Close the loop). Each moved case remembers
 * who held it before and why, so the history of the case reads "moved from Muhannad: on leave". With the backend on, nothing moves
 * unless every receiver can take cases.
 */
export async function moveCalls(itemIds: readonly string[], toUserIds: readonly string[], byUserId: string, reason: 'leave' | 'left' | 'manual'): Promise<void> {
  if (!itemIds.length || !toUserIds.length) return
  if (apiEnabled) {
    const res = await api.post<{ moved: number; rows: DetractorCallItem[] }>('/close-the-loop/move', { itemIds, toUserIds, reason })
    keep(res.rows)
    return
  }
  const at = new Date().toISOString()
  const next = { ...current() }
  itemIds.forEach((id, i) => {
    const prev = next[id]
    next[id] = { userId: toUserIds[i % toUserIds.length], at, byUserId, movedFrom: prev?.userId, movedReason: reason, askedAgain: prev?.askedAgain }
  })
  write(next)
}
