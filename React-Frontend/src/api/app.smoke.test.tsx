// @vitest-environment jsdom
// The whole portal opened against a running backend, as a browser would: sign in, load, open pages, change something, see it saved.
// Skipped unless PSICX_API=1. Run after the seed:  PSICX_API=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest app.smoke
import { describe, expect, it } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider, MutationCache } from '@tanstack/react-query'
import { api } from './client'
import { signInWith } from './auth'
import { boot, hydrateFromApi, syncCollections, type CollectionDoc } from './collections'
import { apiEnabled } from './config'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

run('the portal on the real backend', () => {
  it('opens Home and the customers list from the database, and a change is saved', async () => {
    expect(apiEnabled).toBe(true)
    await signInWith('cx.manager@psi.sample')
    await hydrateFromApi()
    expect(boot.signedIn).toBe(true)
    window.matchMedia ??= ((q: string) => ({ matches: false, media: q, onchange: null, addListener: () => {}, removeListener: () => {}, addEventListener: () => {}, removeEventListener: () => {}, dispatchEvent: () => false }) as MediaQueryList)
    window.history.pushState({}, '', '/customers')

    const { default: App } = await import('../App')
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } }, mutationCache: new MutationCache({ onSuccess: () => syncCollections() }) })
    render(
      <QueryClientProvider client={qc}>
        <App />
      </QueryClientProvider>,
    )
    // a sample customer from the seeded "persons" collection shows on the page
    const persons = boot.docs.get('persons')?.value as { name: string }[]
    expect(persons.length).toBeGreaterThan(0)
    await waitFor(() => expect(document.body.textContent).toContain(persons[0].name), { timeout: 40_000 })

    // a change made through the data layer is sent back with a new version
    const { mock, latency } = await import('../services/mockStore')
    await latency(0)
    const before = boot.docs.get('glossary-terms')?.version ?? 0
    ;(mock.MOCK_GLOSSARY_TERMS as unknown[]).push({ ...(mock.MOCK_GLOSSARY_TERMS[0] as object), id: `smoke-${Date.now()}` })
    await syncCollections()
    expect(boot.docs.get('glossary-terms')?.version).toBe(before + 1)
    const stored = await api.get<CollectionDoc>('/collections/glossary-terms')
    expect((stored.value as unknown[]).length).toBe(mock.MOCK_GLOSSARY_TERMS.length)
    expect(screen.queryByText(/Something went wrong/i)).toBeNull()
  })
})
