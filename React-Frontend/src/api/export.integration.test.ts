// @vitest-environment jsdom
// 30 Nov: the server checks the export permission of the person, as it is in the directory, before the browser builds a file, and logs
// the export; someone without it is refused and nothing is logged. Skipped unless PSICX_API=1.
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const { api } = await import('./client')
  return { auth, api }
}

run('exports are checked and logged by the server', () => {
  it('refuses a person without the permission and logs the one who has it', async () => {
    const detail = { en: 'Exported the gifts list (test)', ar: 'صدّر قائمة الهدايا (اختبار)' }
    let s = await as('cx.team@psi.sample')
    await expect(s.api.post('/audit/exported', { detail, path: '/gifts' })).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    await s.api.post('/audit/exported', { detail, path: '/gifts' })
    await s.auth.signOutOfApi()

    s = await as('admin@psi.sample')
    const page = await s.api.get<{ items: { kind: string; email: string; detail: { en: string } }[] }>('/audit?take=100')
    const mine = page.items.filter((x) => x.kind === 'data_exported' && x.detail.en === detail.en)
    expect(mine.length).toBeGreaterThan(0)
    expect(new Set(mine.map((x) => x.email))).toEqual(new Set(['cx.manager@psi.sample'])) // the refused one is not there
    await s.auth.signOutOfApi()
  })
})
