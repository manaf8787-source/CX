import { beforeAll, describe, expect, it } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { useNavigate } from 'react-router-dom'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import * as mock from '@/services/mockData'
import Corrective from './Corrective'

// 26 Nov (owner): the register is a grid of summary cards (id, status, the problem, product, environment, owner, dates); a card opens the
// whole fix in a pop-up (a bottom sheet on a phone). `?fix=` opens it too. The sample fixes since 25 Nov: CA-201 partial (Wallet, legal,
// VIP), CA-202 and CA-203 in progress (Dubai), and two per environment (CA-211 to CA-216: one in progress, one proposed).

beforeAll(() => {
  preferReducedMotion()
  // Radix Select in jsdom.
  Element.prototype.hasPointerCapture ??= () => false
  Element.prototype.releasePointerCapture ??= () => {}
  Element.prototype.scrollIntoView ??= () => {}
})

const T = { timeout: 8000 }
const summaries = () => Array.from(document.querySelectorAll<HTMLElement>('button[data-fix]'))
const summary = (ca: string) => screen.findByRole('button', { name: new RegExp(`^${ca}`) }, T)

/** Opens one fix from its summary card and returns the whole fix (the card inside the pop-up). */
async function openFix(ca: string) {
  await userEvent.click(await summary(ca))
  const dialog = await screen.findByRole('dialog', {}, T)
  return waitFor(() => {
    const li = dialog.querySelector<HTMLElement>(`li[data-fix="${ca}"]`)
    expect(li).not.toBeNull()
    return li!
  })
}

describe('Corrective: the register of summary cards (26 Nov)', () => {
  it('lists every fix as one card that names its id, status and title, with the count', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    await summary('CA-201')
    expect(summaries()).toHaveLength(mock.MOCK_CORRECTIVE_ACTIONS.length)
    expect(screen.getByText(`${mock.MOCK_CORRECTIVE_ACTIONS.length} fixes`)).toBeInTheDocument()
    const card = await summary('CA-212')
    expect(card).toHaveTextContent('Proposed')
    expect(card).toHaveTextContent('Customers are waiting too long for a reply (Abu Dhabi team)')
    expect(card).toHaveTextContent(/Raised .* · Due /)
    // no fix is open until one is asked for
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('a card opens the whole fix in a pop-up: the next-step box, the matrix line, the audit trail and the Trace card', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-203')
    expect(within(li).getAllByRole('region', { name: 'Next step' })[0]).toBeInTheDocument()
    expect(await within(li).findByTestId('matrix-line')).toHaveTextContent('From the matrix')
    expect(within(li).getByTestId('audit-trail')).toBeInTheDocument()
    expect(await within(li).findByTestId('trace-card')).toBeInTheDocument()
    expect(within(li).getByTestId('found-agents')).toHaveTextContent('CX Supervisor: 6 checks passed')
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })

  it('?fix=CA-203 opens that fix in the pop-up, and closing it takes the fix out of the address', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective?fix=CA-203' })
    const dialog = await screen.findByRole('dialog', {}, T)
    expect(dialog.querySelector('li[data-fix="CA-203"]')).not.toBeNull()
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(screen.getByTestId('location')).toHaveTextContent('/actions/corrective')
  })

  it('folds the hand-offs under the fixes, collapsed, with the title and subtitle', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const block = await screen.findByTestId('handoffs-block', {}, T)
    const trigger = within(block).getByRole('button', { name: /One-customer corrections handed to other systems/ })
    expect(trigger).toHaveAttribute('aria-expanded', 'false')
    expect(trigger).toHaveTextContent('(hand-offs: recorded and checked, no clock)')
    await userEvent.click(trigger)
    expect(await screen.findByRole('heading', { name: 'Hand-off rules by signal type' })).toBeInTheDocument()
  })
})

/** A link to the same page without a query, to see the filter follow the URL. */
function Jump({ to }: { to: string }) {
  const navigate = useNavigate()
  return <button onClick={() => navigate(to)}>jump to {to}</button>
}

describe('Corrective: ?status= opens the register on one status (the guided tour uses it)', () => {
  const filter = () => screen.getByRole('combobox', { name: 'All statuses' })
  const proposed = mock.MOCK_CORRECTIVE_ACTIONS.filter((f) => f.status === 'proposed').length

  it('?status=proposed lists only the fixes waiting for a yes, and the filter says so', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective?status=proposed' })
    await summary('CA-212')
    expect(summaries()).toHaveLength(proposed)
    expect(screen.getByText(`${proposed} fixes`)).toBeInTheDocument()
  })

  it('no query, or one it does not know, lists every fix', async () => {
    const { unmount } = renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    await summary('CA-201')
    expect(summaries()).toHaveLength(mock.MOCK_CORRECTIVE_ACTIONS.length)
    unmount()
    renderWithProviders(<Corrective />, { route: '/actions/corrective?status=nonsense' })
    await summary('CA-201')
    expect(summaries()).toHaveLength(mock.MOCK_CORRECTIVE_ACTIONS.length)
  })

  it('follows the query when it changes', async () => {
    renderWithProviders(
      <>
        <Corrective />
        <Jump to="/actions/corrective?status=proposed" />
        <Jump to="/actions/corrective" />
      </>,
      { route: '/actions/corrective' },
    )
    await summary('CA-201')
    await userEvent.click(screen.getByRole('button', { name: 'jump to /actions/corrective?status=proposed' }))
    await waitFor(() => expect(summaries()).toHaveLength(proposed))
    await userEvent.click(screen.getByRole('button', { name: 'jump to /actions/corrective' }))
    await waitFor(() => expect(summaries()).toHaveLength(mock.MOCK_CORRECTIVE_ACTIONS.length))
    void filter
  })
})

describe('Corrective: every fix in full (v40 F07, F11, F21, F22, F33)', () => {
  it('a proposed fix reads the approval sentence with its window, and offers Decide', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-212')
    expect(li).toHaveTextContent('The responsible manager approves, changes, rejects, or asks for an investigation')
    expect(li).toHaveTextContent('within 5 working days')
    expect(within(li).getByRole('button', { name: 'Decide' })).toBeInTheDocument()
  })

  it('a fix in progress reads "the owner does the fix", by its due date, and offers "Done, start the 60-day check"', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-203')
    expect(li).toHaveTextContent('The owner does the fix and marks it done')
    expect(li).toHaveTextContent(/by the due date, /)
    expect(within(li).getByRole('button', { name: 'Done, start the 60-day check' })).toBeInTheDocument()
  })

  it('the employee fix names the direct manager, has no resolve clock ("–"), and the Matrix button opens that product', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-203')
    const line = await within(li).findByTestId('matrix-line')
    expect(line).toHaveTextContent('From the matrix (PSI Real Estate)')
    expect(line).toHaveTextContent('receiver Direct manager of the agent')
    expect(line).toHaveTextContent('respond 9 h')
    expect(line).toHaveTextContent('resolve –')
    // the cells are decided (set 19 Nov): a quiet tag says so, and there is no [Proposed]
    expect(within(line).getByText('Set 19 Nov · titles adjustable until 28 Nov')).toBeInTheDocument()
    expect(within(line).queryByText('[Proposed]')).not.toBeInTheDocument()
    expect(within(line).getByRole('link', { name: 'Matrix' })).toHaveAttribute('href', '/settings/escalation-matrix?product=re')
    // not VIP-related: no tag, the row as it is
    expect(line).not.toHaveAttribute('data-vip')
    expect(within(li).queryByTestId('fix-vip-tag')).not.toBeInTheDocument()
  })

  it('a VIP-related fix (its pattern includes a person tagged VIP) shows "VIP · clocks halved" and reads the VIP version of its matrix row', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-201')
    expect(await within(li).findByTestId('fix-vip-tag')).toHaveTextContent('VIP · clocks halved')
    const line = await within(li).findByTestId('matrix-line')
    expect(line).toHaveAttribute('data-vip', 'true')
    // Wallet, legal and privacy: Legal | Information Security lead · CX manager · Head of Investor Relations | – | 1 | 9, as the rule changes it
    expect(line).toHaveTextContent('From the matrix (PSI Wallet)')
    expect(line).toHaveTextContent('receiver Legal')
    expect(line).toHaveTextContent('informed Head of the environment · Information Security lead · CX manager · Head of Investor Relations')
    expect(line).toHaveTextContent('backup CX manager')
    expect(line).toHaveTextContent('respond ½ h')
    expect(line).toHaveTextContent('resolve 4.5 h')
    expect(within(line).getByTestId('matrix-vip-note')).toHaveTextContent('VIP rule applied: both clocks halved')
  })

  it('a VIP-related service fix halves both clocks of its row (CA-215: respond 2 h, resolve 13.5 h)', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-215')
    const line = await within(li).findByTestId('matrix-line')
    await waitFor(() => expect(line).toHaveAttribute('data-vip', 'true'))
    expect(line).toHaveTextContent('receiver Sales manager (environment)')
    expect(line).toHaveTextContent('respond 2 h')
    expect(line).toHaveTextContent('resolve 13.5 h')
  })

  it('says the VIP tag in Arabic', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective', lang: 'ar' })
    const li = await openFix('CA-201')
    expect(await within(li).findByTestId('fix-vip-tag')).toHaveTextContent('VIP · المهل مُنصَّفة')
    const line = await within(li).findByTestId('matrix-line')
    expect(line).toHaveTextContent('رئيس البيئة · مسؤول أمن المعلومات · مدير تجربة العملاء · رئيس علاقات المستثمرين')
  })

  it('"How the AI found this" carries Arabic chips and the Who does what button', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective', lang: 'ar' })
    const li = await openFix('CA-212')
    const chips = await within(li).findByTestId('found-agents')
    expect(chips).toHaveTextContent('الوكيل 3')
    expect(chips).toHaveTextContent('الوكيل 5')
    expect(chips).toHaveTextContent('سوبرفايزر CX: اجتاز 6 فحوصات')
    expect(within(chips).getByRole('link', { name: 'من يفعل ماذا' })).toHaveAttribute('href', '/settings/ai-team?tab=how')
    expect(li).toHaveTextContent('الخطوة التالية')
  })

  it('L&D sees only the training-gap fixes and cannot act on them', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective', role: 'ld' })
    await summary('CA-202')
    const training = mock.MOCK_CORRECTIVE_ACTIONS.filter((f) => f.kind === 'training_gap')
    expect(summaries()).toHaveLength(training.length)
    const li = await openFix('CA-202')
    expect(within(li).queryByRole('button', { name: /^(Decide|Start|Done, start)/ })).not.toBeInTheDocument()
  })

  it('the HR specialist reads the fixes but gets no action button', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective', role: 'hrspec' })
    const li = await openFix('CA-203')
    expect(within(li).queryByRole('button', { name: /^(Decide|Start|Done, start)/ })).not.toBeInTheDocument()
  })
})

// These write to the shared sample store, so they run last.
describe('Corrective: decisions and status changes write the audit trail (v40 F21)', () => {
  it('"Done, start the 60-day check" writes an audit line, schedules the check 60 days out and moves the box to the check step', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-203')
    const fix = mock.MOCK_CORRECTIVE_ACTIONS.find((f) => f.id === 'ca-3')!
    const before = fix.auditLog.length
    await userEvent.click(within(li).getByRole('button', { name: 'Done, start the 60-day check' }))
    // the owner says what was done before the check starts (a sentence is required)
    const done = await screen.findByRole('dialog', { name: 'Mark the fix done' }, T)
    await userEvent.type(within(done).getByRole('textbox', { name: /What exactly did you do\?/ }), 'Coached the agent on the reply time and checked ten replies.')
    await userEvent.click(within(done).getByRole('button', { name: 'Mark done' }))
    await waitFor(() => expect(fix.status).toBe('verification'))
    expect(fix.completion?.note).toBe('Coached the agent on the reply time and checked ten replies.')
    // two lines: what was done, and the status change
    expect(fix.auditLog).toHaveLength(before + 2)
    expect(fix.auditLog.map((e) => e.what.en)).toContain('What was done: Coached the agent on the reply time and checked ten replies.')
    expect(fix.auditLog.map((e) => e.what.en)).toContain('Marked done; the 60-day check is scheduled')
    const days = (Date.parse(fix.verificationDueAt) - Date.now()) / 86_400_000
    expect(days).toBeGreaterThan(59)
    expect(days).toBeLessThan(61)
    await waitFor(() => expect(within(li).getByTestId('audit-trail')).toHaveTextContent('Marked done; the 60-day check is scheduled'))
    await waitFor(() => expect(li).toHaveTextContent('Agent 6 counts the same signals again'))
  })

  // an employee fix has no resolve clock in the matrix, so its due date falls back to Agent 5's 14 days
  it('approving a proposed employee fix writes the decision and sets the fallback due date', async () => {
    renderWithProviders(<Corrective />, { route: '/actions/corrective' })
    const li = await openFix('CA-212')
    const fix = mock.MOCK_CORRECTIVE_ACTIONS.find((f) => f.id === 'ca-auh-12')!
    const before = fix.auditLog.length
    await userEvent.click(within(li).getByRole('button', { name: 'Decide' }))
    const dialog = await screen.findByRole('dialog', { name: 'Decide this corrective action' }, T)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save decision' }))
    await waitFor(() => expect(fix.status).toBe('approved'))
    expect(fix.dueSource).toBe('fallback')
    expect(fix.auditLog).toHaveLength(before + 1)
    expect(fix.auditLog.at(-1)).toMatchObject({ byRole: 'cxmgr', what: { en: 'Approved' } })
  })
})
