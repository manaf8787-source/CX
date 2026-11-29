// @vitest-environment jsdom
// The HR referral from a mystery shopper case (on /ms/cases since 29 Nov), end to end, as four different people on one database. Skipped unless PSICX_API=1.
// Needs the sample data (run the seed first): the Dubai case sc-405 proposes "Refer to HR for a conduct review" as action 1.
import { describe, expect, it, vi } from 'vitest'
import { renderHook, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip
const CASE = 'sc-405'

/** Signs in as this person and loads the portal's data as the browser would, in a fresh copy of every module. */
async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const store = await import('../services/mockStore')
  await store.latency(0)
  const queries = await import('../services/queries')
  const qc = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>
  return { auth, col, mock: store.mock, queries, wrapper }
}

run('HR referral from a mystery shopper case', () => {
  it('goes from the CX manager to the environment manager, to the HR officer, and shows to the HR director', async () => {
    // 1. CX manager checks the evidence: the case goes to its owner
    let s = await as('cx.manager@psi.sample')
    const c0 = s.mock.MOCK_SHOPPER_CASES.find((c) => c.id === CASE)
    expect(c0?.proposedActions[0].kind).toBe('hr')
    if (c0!.status === 'open') {
      const { result } = renderHook(() => s.queries.useReviewShopperCase(), { wrapper: s.wrapper })
      await result.current.mutateAsync({ caseId: CASE, approve: true, by: 'CX manager' })
      await s.col.syncCollections()
    }
    await s.auth.signOutOfApi()

    // 2. The Dubai environment manager approves the HR referral
    s = await as('env.manager@psi.sample')
    expect(s.mock.MOCK_SHOPPER_CASES.find((c) => c.id === CASE)?.status).toBe('owner_decision')
    {
      const { result } = renderHook(() => s.queries.useDecideShopperCaseAction(), { wrapper: s.wrapper })
      await result.current.mutateAsync({ caseId: CASE, n: 1, decision: 'confirmed', note: 'Sent the recording to HR', plannedFor: '2026-12-01', by: 'Dubai CEO' })
      await s.col.syncCollections()
    }
    const decided = s.mock.MOCK_SHOPPER_CASES.find((c) => c.id === CASE)!
    expect(decided.proposedActions[0].hr?.status).toBe('referred')
    expect(decided.isConductIssue).toBe(true)
    await s.auth.signOutOfApi()

    // 3. The HR officer: loads only the shopper cases, has the referral in the inbox, marks it done
    s = await as('hr.officer@psi.sample')
    expect(s.col.boot.me?.roleId).toBe('hrofficer')
    const names = [...s.col.boot.docs.keys()]
    // 29 Nov: the cases come from /ms/cases, and the HR officer gets only the ones with an HR referral
    expect(s.col.boot.shopperCases.map((c) => c.id)).toContain(CASE)
    expect(s.col.boot.shopperCases.every((c) => c.proposedActions.some((p) => !!p.hr))).toBe(true)
    for (const n of ['persons', 'interactions', 'corrective-actions', 'voc-detail', 'hr-pool']) expect(names).not.toContain(n)
    const { api } = await import('./client')
    await expect(api.get('/collections/persons')).rejects.toMatchObject({ status: 403 })
    const { shopperInboxItems } = await import('../data/shopperInbox')
    const { DEFAULT_WORKFLOW } = await import('../data/shopperWorkflow')
    const inbox = shopperInboxItems('hrofficer', undefined, s.mock.MOCK_SHOPPER_CASES, DEFAULT_WORKFLOW)
    expect(inbox.map((i) => i.id)).toContain(`shopper:hr:${CASE}:1`)
    // the environment manager's own inbox no longer asks them to mark it done
    expect(shopperInboxItems('envmgmt', 'Dubai', s.mock.MOCK_SHOPPER_CASES, DEFAULT_WORKFLOW).some((i) => i.id === `shopper:hr:${CASE}:1`)).toBe(false)
    {
      const { result } = renderHook(() => s.queries.useMarkShopperActionDone(), { wrapper: s.wrapper })
      // no closing without a comment
      await expect(result.current.mutateAsync({ caseId: CASE, n: 1, note: '  ', by: 'HR officer' })).rejects.toThrow(/comment/)
      await result.current.mutateAsync({ caseId: CASE, n: 1, note: 'Conduct review held, written warning', by: 'HR officer' })
      await waitFor(() => expect(result.current.isSuccess).toBe(true))
      await s.col.syncCollections()
    }
    expect(shopperInboxItems('hrofficer', undefined, s.mock.MOCK_SHOPPER_CASES, DEFAULT_WORKFLOW).map((i) => i.id)).not.toContain(`shopper:hr:${CASE}:1`)
    await s.auth.signOutOfApi()

    // 4. The HR director sees the referral done, on the HR team performance numbers (same register)
    s = await as('hr.director@psi.sample')
    const seen = s.mock.MOCK_SHOPPER_CASES.find((c) => c.id === CASE)!
    expect(seen.isConductIssue).toBe(true)
    expect(seen.proposedActions[0].hr).toMatchObject({ status: 'done', by: 'HR officer' })
    expect(seen.proposedActions[0].doneNote).toBe('Conduct review held, written warning')
    await s.auth.signOutOfApi()

    // 5. Every step is in the Super admin's audit log, with who did it
    s = await as('admin@psi.sample')
    const { api: adminApi } = await import('./client')
    await new Promise((r) => setTimeout(r, 300))
    const log = (await adminApi.get<{ items: { email: string; detail: { en: string } }[] }>('/audit?take=200')).items
    const has = (email: string, text: RegExp) => log.some((e) => e.email === email && text.test(e.detail.en))
    expect(has('cx.manager@psi.sample', /SC-405: evidence checked, sent to the owner/)).toBe(true)
    expect(has('env.manager@psi.sample', /SC-405: approved action 1 and referred it to HR/)).toBe(true)
    expect(has('hr.officer@psi.sample', /SC-405: HR closed action 1 · "Conduct review held/)).toBe(true)
    await s.auth.signOutOfApi()
  })
})
