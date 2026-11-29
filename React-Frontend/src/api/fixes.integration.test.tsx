// @vitest-environment jsdom
// Problems and fixes on the fix engine, through the screens' own functions. Skipped unless PSICX_API=1 (run the seed first).
import { describe, expect, it, vi } from 'vitest'
import { renderHook } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import type { CorrectiveAction, Investigation } from '../types'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string, roleId: string) {
  vi.resetModules()
  sessionStorage.clear()
  localStorage.setItem('psicx.role', roleId)
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const store = await import('../services/mockStore')
  await store.latency(0)
  const { RoleProvider } = await import('../auth/RoleContext')
  const qc = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={qc}>
      <RoleProvider>{children}</RoleProvider>
    </QueryClientProvider>
  )
  const { api } = await import('./client')
  return { auth, col, mock: store.mock, wrapper, api }
}

run('Problems and fixes on the fix engine', () => {
  it('decides, works, checks and investigates through the engine, which keeps the record', async () => {
    let s = await as('cx.manager@psi.sample', 'cxmgr')
    expect(s.mock.MOCK_CORRECTIVE_ACTIONS.length).toBeGreaterThan(0)
    const proposed = s.mock.MOCK_CORRECTIVE_ACTIONS.find((f) => f.status === 'proposed' && !f.decision)!
    expect(proposed).toBeTruthy()
    const q = await import('../services/queries')
    const v40 = await import('../services/queriesV40')

    // 1. approve: the engine sets the due date from the matrix (or 14 days) and writes the trail
    const { result: decide } = renderHook(() => q.useDecideCorrectiveAction(), { wrapper: s.wrapper })
    await decide.current.mutateAsync({ id: proposed.id, decision: 'approved' })
    let server = await s.api.get<CorrectiveAction>(`/fixes/${proposed.id}`)
    expect(server.status).toBe('approved')
    expect(server.dueSource).toBeTruthy()
    expect(s.mock.MOCK_CORRECTIVE_ACTIONS.find((f) => f.id === proposed.id)?.status).toBe('approved')
    // the engine refuses deciding twice
    await expect(decide.current.mutateAsync({ id: proposed.id, decision: 'approved' })).rejects.toMatchObject({ status: 409 })

    // 2. start, then done (what was done is required), then the 60-day verdict
    const { result: setStatus } = renderHook(() => v40.useSetFixStatus(), { wrapper: s.wrapper })
    await setStatus.current.mutateAsync({ id: proposed.id, status: 'in_progress' })
    await expect(setStatus.current.mutateAsync({ id: proposed.id, status: 'verification', completion: { note: ' ', doneOn: '2026-11-29' } })).rejects.toMatchObject({ status: 400 })
    await setStatus.current.mutateAsync({ id: proposed.id, status: 'verification', completion: { note: 'Briefed the team', doneOn: '2026-11-29' } })
    await setStatus.current.mutateAsync({ id: proposed.id, status: 'partial' })
    server = await s.api.get<CorrectiveAction>(`/fixes/${proposed.id}`)
    expect(server.status).toBe('partial')
    expect(server.completion?.note).toBe('Briefed the team')
    expect(server.auditLog.length).toBeGreaterThanOrEqual(4)

    // 3. after a partial result: a second step (a new fix on the engine), then accept the parent as is
    const fv = await import('../services/fixVerdictQueries')
    const { result: second } = renderHook(() => fv.useRequestSecondStep(), { wrapper: s.wrapper })
    const child = await second.current.mutateAsync({ parentId: proposed.id })
    expect(child.parentFixId).toBe(proposed.id)
    expect((await s.api.get<CorrectiveAction>(`/fixes/${child.id}`)).status).toBe('proposed')
    const { result: accept } = renderHook(() => fv.useAcceptFixAsIs(), { wrapper: s.wrapper })
    await accept.current.mutateAsync({ id: proposed.id })
    expect((await s.api.get<CorrectiveAction>(`/fixes/${proposed.id}`)).status).toBe('effective')

    // 4. an investigation requested on a pattern, then its result recorded
    const pattern = s.mock.MOCK_CORRECTIVE_ACTIONS.find((f) => f.patternId)!.patternId!
    const { result: req } = renderHook(() => q.useRequestInvestigation(), { wrapper: s.wrapper })
    const inv = (await req.current.mutateAsync({ patternId: pattern, kind: 'customer_interviews', requestedCount: 5, environment: 'Dubai team' })) as Investigation
    const { result: ret } = renderHook(() => q.useReturnInvestigation(), { wrapper: s.wrapper })
    await ret.current.mutateAsync({ id: inv.id, resultSummary: 'Customers wait for the second reply' })
    const invs = await s.api.get<Investigation[]>('/investigations')
    expect(invs.find((i) => i.id === inv.id)).toMatchObject({ status: 'returned', doneCount: 5 })

    // 5. nothing of this went to the collections any more
    await expect(s.api.get('/collections/corrective-actions')).rejects.toMatchObject({ status: 404 })
    await s.auth.signOutOfApi()

    // 6. the engine filters by role: L&D sees only training gaps
    s = await as('ld@psi.sample', 'ld')
    const ld = await s.api.get<CorrectiveAction[]>('/fixes')
    expect(s.mock.MOCK_CORRECTIVE_ACTIONS.length).toBe(ld.length)
    expect(ld.length).toBeGreaterThan(0)
    expect(ld.every((f) => f.kind === 'training_gap')).toBe(true)
    await s.auth.signOutOfApi()
  })
})
