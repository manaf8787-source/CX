import { beforeAll, beforeEach, describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import type { ReactNode } from 'react'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import { AssistantContext } from '@/components/ai/AssistantContext'
import { canUseAssistant } from '@/auth/access'
import type { RoleId } from '@/types'
import Home from './Home'

beforeAll(() => preferReducedMotion())
beforeEach(() => localStorage.clear())

/** Home inside the same assistant context the shell provides: only some roles have the assistant (KB §13). */
function renderHome({ role, lang }: { role: RoleId; lang?: 'en' | 'ar' }) {
  const ui: ReactNode = (
    <AssistantContext.Provider value={{ available: canUseAssistant(role), open: () => {} }}>
      <Home />
    </AssistantContext.Provider>
  )
  return renderWithProviders(ui, { role, lang })
}

// 26 Nov (owner): the brief is "your day in N numbers", one tile each, in a list named "Daily brief"
const loaded = async (name = 'Daily brief') => {
  // The brief arrives once the registers have loaded.
  await screen.findByRole('list', { name }, { timeout: 8000 })
  await waitFor(() => expect(screen.queryAllByRole('status')).toHaveLength(0), { timeout: 8000 })
}

describe('Home (v40 F01)', () => {
  // 25 Nov (owner): the six steps moved to "The AI team" page; Home opens with the search, then the day in numbers
  it('shows the search, the Daily brief, the three things, the products and the work today, in that order', async () => {
    renderHome({ role: 'cxmgr' })
    await loaded()
    expect(screen.queryByRole('navigation', { name: 'The six steps, with live counts' })).not.toBeInTheDocument()
    const order = ['Find a person, or ask', 'Daily brief · 07:00', 'New here? Three things to know', 'How customers feel, per product', 'Your work today']
    const html = document.body.textContent ?? ''
    const positions = order.map((s) => html.indexOf(s))
    expect(positions.every((p) => p >= 0), JSON.stringify(positions)).toBe(true)
    expect([...positions].sort((a, b) => a - b)).toEqual(positions)
  })

  it('shows the CX manager its day in nine numbers, each opening its page', async () => {
    renderHome({ role: 'cxmgr' })
    const list = within(await screen.findByRole('list', { name: 'Daily brief' }, { timeout: 8000 }))
    expect(screen.getByRole('heading', { level: 2, name: 'Your day in nine numbers' })).toBeInTheDocument()
    const hrefs = list.getAllByRole('listitem').map((li) => li.querySelector('a')?.getAttribute('href'))
    expect(hrefs).toEqual(['/overview', '/overview', '/detractors', '/actions/signals', '/actions/corrective', '/actions/shopper-cases', '/close-the-loop', '/runaway', '/settings/public-mentions'])
    expect(list.getByRole('link', { name: /^NPS · PSI Real Estate/ })).toBeInTheDocument()
    expect(list.getByRole('link', { name: /^Customers to call/ })).toHaveAttribute('href', '/close-the-loop')
  })

  it('shows one indicator card per live product with NPS, CSAT and CES, the plain sentences and a "?" on each', async () => {
    renderHome({ role: 'cxmgr' })
    await loaded()
    const heading = screen.getByRole('heading', { level: 2, name: 'How customers feel, per product' })
    const section = heading.closest('section')!
    const cards = section.querySelectorAll('[data-product]')
    expect([...cards].map((c) => c.getAttribute('data-product'))).toEqual(['re', 'af'])
    const re = within(cards[0] as HTMLElement)
    expect(re.getByRole('heading', { level: 3, name: 'PSI Real Estate' })).toBeInTheDocument()
    expect(re.getByText(/\d+ answers, 90 days/)).toBeInTheDocument()
    expect(re.getByText('would recommend us')).toBeInTheDocument()
    expect(re.getByText('happy with the last step')).toBeInTheDocument()
    expect(re.getByText('found it easy')).toBeInTheDocument()
    expect(re.getByRole('button', { name: /What NPS means/ })).toBeInTheDocument()
    expect(re.getByRole('button', { name: /What CSAT means/ })).toBeInTheDocument()
    expect(re.getByRole('button', { name: /What CES/ })).toBeInTheDocument()
    expect(re.getByRole('link', { name: /Open PSI Real Estate/ })).toHaveAttribute('href', '/products/re')
    expect(re.getByRole('link', { name: 'All numbers' })).toHaveAttribute('href', '/overview')
    // No group figure, and no hidden product.
    expect(section.textContent).not.toMatch(/PSI Club|Tour Estate|PSI Events|PSI Wallet/)
  })

  it('the "?" beside CES opens the v40 definition: 1 to 5, the share who answered 4 or 5', async () => {
    renderHome({ role: 'cxmgr' })
    await loaded()
    const cards = document.querySelectorAll('[data-product="re"]')
    await userEvent.click(within(cards[0] as HTMLElement).getByRole('button', { name: /What CES/ }))
    const pop = await screen.findByText(/1 to 5 scale/)
    expect(pop.textContent).toMatch(/4 or 5/)
    expect(pop.textContent).not.toMatch(/1 to 7/)
  })

  it('"New here? Three things to know" is open by default, has three items, and remembers it was closed', async () => {
    const { unmount } = renderHome({ role: 'cxmgr' })
    const trigger = screen.getByRole('button', { name: 'New here? Three things to know' })
    expect(trigger).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByText(/The portal does one thing/)).toBeInTheDocument()
    expect(screen.getByText(/Three numbers say how customers feel/)).toBeInTheDocument()
    expect(screen.getByText(/Every record shows where it is on the six steps/)).toBeInTheDocument()
    await userEvent.click(trigger)
    expect(trigger).toHaveAttribute('aria-expanded', 'false')
    expect(localStorage.getItem('psicx.home.startHere')).toBe('closed')
    unmount()
    renderHome({ role: 'cxmgr' })
    expect(screen.getByRole('button', { name: 'New here? Three things to know' })).toHaveAttribute('aria-expanded', 'false')
  })

  it('"Your work today" counts the items on the role, shows at most four rows with day chips, and opens the inbox', async () => {
    renderHome({ role: 'cxmgr' })
    await loaded()
    expect(screen.getByText(/\d+ items on you, \d+ urgent\. Each has a day count\./)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Open my inbox/ })).toHaveAttribute('href', '/inbox')
    const rows = within(screen.getByRole('list', { name: 'First rows of my inbox' })).getAllByRole('listitem')
    expect(rows.length).toBeGreaterThan(0)
    expect(rows.length).toBeLessThanOrEqual(4)
    // The CX manager's first row is a public comment, not one of the six steps: no next-step box (see the team lead below)
    expect(screen.queryByRole('region', { name: 'Next step' })).not.toBeInTheDocument()
  })

  it('"Your work today" says where the first row sits on the six steps when it is one (a team lead’s fix)', async () => {
    renderHome({ role: 'teamlead' })
    await loaded()
    expect(await screen.findByRole('region', { name: 'Next step' }, { timeout: 8000 })).toBeInTheDocument()
  })

  it('has the one search, with the example requests for a role that has the assistant', async () => {
    renderHome({ role: 'cxmgr' })
    expect(screen.getByRole('heading', { level: 2, name: 'Find a person, or ask' })).toBeInTheDocument()
    expect(screen.getByPlaceholderText(/A name, a mobile, an ID, or a question: who left from Dubai this month\?/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Go' })).toBeInTheDocument()
  })

  it('a team lead sees its own product only, and plain text for a number whose page it cannot open', async () => {
    renderHome({ role: 'teamlead' })
    await loaded()
    expect(screen.getByRole('heading', { level: 2, name: 'Your day in four numbers' })).toBeInTheDocument()
    const cards = document.querySelectorAll('[data-product]')
    expect([...cards].map((c) => c.getAttribute('data-product'))).toEqual(['re'])
    expect(screen.queryByRole('link', { name: 'All numbers' })).not.toBeInTheDocument()
    const tiles = within(screen.getByRole('list', { name: 'Daily brief' })).getAllByRole('listitem')
    expect(tiles.map((t) => t.textContent!.split(/\d/)[0])).toEqual(['NPS · PSI Real Estate+', 'Signals, ', 'Waiting for your yes', 'Shopper cases'])
    // the NPS tile is not a link: the Overview is not open to this role; no call list outside CX
    expect(within(tiles[0]).queryByRole('link')).not.toBeInTheDocument()
    expect(screen.queryByText(/^Customers to call/)).not.toBeInTheDocument()
  })

  it('a role without the assistant gets the plain person search', async () => {
    renderHome({ role: 'teamlead' })
    expect(screen.getByRole('heading', { level: 2, name: 'Find a person' })).toBeInTheDocument()
    expect(screen.getByPlaceholderText('A name, a mobile or an ID')).toBeInTheDocument()
  })

  it('Marketing sees the drifting and public numbers, with links only to pages it can open', async () => {
    renderHome({ role: 'marketing' })
    await loaded()
    const list = within(screen.getByRole('list', { name: 'Daily brief' }))
    expect(list.getByRole('link', { name: /^Drifting away/ })).toHaveAttribute('href', '/runaway')
    expect(list.getByRole('link', { name: /^Public comments/ })).toHaveAttribute('href', '/settings/public-mentions')
    expect(list.queryByText(/^Signals, 30 days/)).not.toBeInTheDocument()
    expect(list.queryAllByRole('link').some((l) => l.getAttribute('href') === '/overview')).toBe(false)
  })

  it('speaks Arabic with the Arabic strings of the prototype', async () => {
    renderHome({ role: 'cxmgr', lang: 'ar' })
    expect(document.documentElement.dir).toBe('rtl')
    expect(screen.getByRole('button', { name: 'جديد هنا؟ ثلاثة أشياء تعرفها' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'كيف يشعر الزبائن، لكل منتج' })).toBeInTheDocument()
    expect(screen.getByRole('heading', { level: 2, name: 'ابحث عن شخص، أو اسأل' })).toBeInTheDocument()
    await loaded('الموجز اليومي')
    expect(screen.getByRole('heading', { level: 2, name: 'يومك في تسعة أرقام' })).toBeInTheDocument()
    expect(screen.getByText('الموجز اليومي · 07:00')).toBeInTheDocument()
    expect(screen.getByText('شغلك اليوم')).toBeInTheDocument()
    expect(screen.getAllByText('يوصون بنا').length).toBeGreaterThan(0)
  })
})
