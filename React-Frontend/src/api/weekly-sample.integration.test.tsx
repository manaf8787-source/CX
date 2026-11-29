// @vitest-environment jsdom
// 29 Nov: the weekly sample on the server. The CX team marks a content row wrong (it becomes a supervisor test), the Internal Audit and
// Marketing Lead cannot judge it, and changing it back drops the test. Skipped unless PSICX_API=1. Run the seed first.
import { describe, expect, it, vi } from 'vitest'
import { renderHook } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const store = await import('../services/mockStore')
  await store.latency(0)
  const q = await import('../services/queriesV40')
  const qc = new QueryClient()
  const wrapper = ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>
  const { api } = await import('./client')
  return { auth, mock: store.mock, q, wrapper, api }
}

run('weekly sample on the server', () => {
  it('judges, makes a supervisor test, and gives it back', async () => {
    let s = await as('cx.team@psi.sample')
    const row = s.mock.MOCK_WEEKLY_SAMPLE.find((i) => i.reader === 'cx' && i.verdict === null)!
    expect(row).toBeTruthy()
    const { result } = renderHook(() => s.q.useJudgeSample(), { wrapper: s.wrapper })
    await result.current.mutateAsync({ id: row.id, right: false })
    expect(s.mock.MOCK_SUPERVISOR_TESTS.some((t) => t.fromSampleId === row.id)).toBe(true)
    await s.auth.signOutOfApi()

    s = await as('audit@psi.sample')
    await expect(s.api.post(`/weekly-sample/${row.id}/verdict`, { right: true })).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()

    s = await as('cx.team@psi.sample')
    expect(s.mock.MOCK_WEEKLY_SAMPLE.find((i) => i.id === row.id)?.verdict).toBe(false)
    const h = renderHook(() => s.q.useJudgeSample(), { wrapper: s.wrapper })
    await h.result.current.mutateAsync({ id: row.id, right: true })
    expect(s.mock.MOCK_SUPERVISOR_TESTS.some((t) => t.fromSampleId === row.id)).toBe(false)
    await s.auth.signOutOfApi()
  })
})
