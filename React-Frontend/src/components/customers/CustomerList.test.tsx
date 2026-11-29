import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import * as mock from '@/services/mockData'

const downloadCsv = vi.fn()
vi.mock('@/utils/csv', () => ({ downloadCsv: (...a: unknown[]) => downloadCsv(...a) }))

import { writeSession } from '@/auth/session'
import { setUserExport } from '@/data/users'
import { CustomerList } from './CustomerList'

/** 26 Nov (owner): exporting is a per-person privilege, so an export test signs in as a person (the CX manager holds it in the sample). */
const signInAs = (userId: string, email: string) => writeSession({ userId, email, displayName: null, signedInAt: '2026-11-29T09:00:00Z' })

// Pages load their sample after a short delay and a full run is busy: give a test room.
vi.setConfig({ testTimeout: 20_000 })

beforeAll(() => {
  preferReducedMotion()
  // Radix Select in jsdom.
  Element.prototype.hasPointerCapture ??= () => false
  Element.prototype.releasePointerCapture ??= () => {}
  Element.prototype.scrollIntoView ??= () => {}
})
beforeEach(() => downloadCsv.mockClear())

const loaded = async () => {
  await screen.findByText('30 people', {}, { timeout: 8000 })
}
const firstPerson = mock.MOCK_PERSONS[4] // p-005, DNCR in the sample

describe('Customers and what they told us (v40 F29)', () => {
  it('lists everyone with the columns, the last feedback, a link per person and the count', async () => {
    renderWithProviders(<CustomerList />, { role: 'cxmgr' })
    await loaded()
    for (const h of ['Person', 'Type', 'Environment', 'Source', 'Product', 'Last contact', 'Last feedback', 'Open', 'Risk']) {
      expect(screen.getAllByRole('columnheader', { name: new RegExp(`^${h}`) }).length).toBeGreaterThan(0)
    }
    expect(screen.getByText('Customers and what they told us')).toBeInTheDocument()
    expect(screen.getByText(/Everyone we have a record of, with the last thing they told us\./)).toBeInTheDocument()
    const link = screen.getAllByRole('link').find((l) => l.getAttribute('href')?.startsWith('/customers/'))!
    expect(link.getAttribute('href')).toMatch(/^\/customers\/p-\d{3}$/)
  })

  it('filters by type and by source, and the count follows', async () => {
    renderWithProviders(<CustomerList />, { role: 'cxmgr' })
    await loaded()
    const buyers = mock.MOCK_PERSONS.filter((p) => p.segment === 'buyer').length
    await userEvent.click(screen.getByRole('combobox', { name: 'Type' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Buyer' }))
    expect(await screen.findByText(`${buyers} people`)).toBeInTheDocument()
    const fromApp = mock.MOCK_PERSONS.filter((p) => p.segment === 'buyer' && p.sourceOfLead === 'website').length
    await userEvent.click(screen.getByRole('combobox', { name: 'Source' }))
    await userEvent.click(await screen.findByRole('option', { name: 'PSI Website' }))
    expect(await screen.findByText(`${fromApp} people`)).toBeInTheDocument()
  })

  it('searches by name for a role that may see names, by reference for the Internal Audit and Marketing Lead', async () => {
    const { unmount } = renderWithProviders(<CustomerList />, { role: 'cxmgr' })
    await loaded()
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search this list' }), firstPerson.name)
    await waitFor(() => expect(screen.getAllByRole('link', { name: firstPerson.name }).length).toBeGreaterThan(0))
    unmount()

    renderWithProviders(<CustomerList />, { role: 'auditmkt' })
    await loaded()
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search this list' }), firstPerson.name)
    // A name finds nobody: the role sees references only.
    expect(await screen.findByText(/No match for/)).toBeInTheDocument()
    await userEvent.clear(screen.getByRole('searchbox', { name: 'Search this list' }))
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search this list' }), 'p-005')
    expect(await screen.findByRole('link', { name: 'P-005' })).toBeInTheDocument()
  })

  it('shows names to the CX manager and only references (P-005) to the Internal Audit and Marketing Lead', async () => {
    const { unmount } = renderWithProviders(<CustomerList />, { role: 'cxmgr' })
    await loaded()
    expect(screen.getAllByRole('link').some((l) => mock.MOCK_PERSONS.some((p) => p.name === l.textContent))).toBe(true)
    unmount()

    renderWithProviders(<CustomerList />, { role: 'auditmkt' })
    await loaded()
    // the person cell is the reference (the row's other cells link to the same record)
    const personLinks = screen.getAllByRole('link').filter((l) => /^P-\d{3}$/.test(l.textContent ?? ''))
    expect(personLinks.length).toBeGreaterThan(0) // one page of the list
    expect(screen.getAllByRole('link').some((l) => mock.MOCK_PERSONS.some((p) => p.name === l.textContent))).toBe(false)
    expect(screen.getByText(/Names and mobiles are not shown to this role/)).toBeInTheDocument()
  })

  it('exports the filtered rows with the mobile for a role that sees names, and without it for the Internal Audit and Marketing Lead', async () => {
    signInAs('u-cxmgr', 'cx.manager@psi.sample')
    const { unmount } = renderWithProviders(<CustomerList />, { role: 'cxmgr' })
    await loaded()
    await userEvent.click(screen.getByRole('button', { name: 'Export list (CSV)' }))
    expect(downloadCsv).toHaveBeenCalledTimes(1)
    const [file, rows] = downloadCsv.mock.calls[0] as [string, Record<string, string>[]]
    expect(file).toMatch(/\.csv$/)
    expect(rows).toHaveLength(30)
    // with the last feedback, the open items and the risk the list shows (the export carries what you see)
    expect(Object.keys(rows[0]).slice(0, 6)).toEqual(['Person', 'Mobile', 'Type', 'Environment', 'Source', 'Last contact'])
    expect(rows[0].Mobile).toMatch(/^\+/)
    unmount()

    downloadCsv.mockClear()
    // the audit lead holds no export privilege in the sample: give it for this test, then take it back
    setUserExport('u-audit', true)
    signInAs('u-audit', 'audit@psi.sample')
    try {
      renderWithProviders(<CustomerList />, { role: 'auditmkt' })
      await loaded()
      await userEvent.click(screen.getByRole('button', { name: 'Export list (CSV)' }))
      const [, audit] = downloadCsv.mock.calls[0] as [string, Record<string, string>[]]
      expect(Object.keys(audit[0])).not.toContain('Mobile')
      expect(Object.keys(audit[0]).slice(0, 5)).toEqual(['Person', 'Type', 'Environment', 'Source', 'Last contact'])
      expect(audit.every((r) => /^P-\d{3}$/.test(r.Person))).toBe(true)
    } finally {
      setUserExport('u-audit', false)
      writeSession(null)
    }
  })

  it('a person without the export privilege sees the button locked, and nothing is written', async () => {
    signInAs('u-cxteam', 'cx.team@psi.sample')
    renderWithProviders(<CustomerList />, { role: 'cxteam' })
    await loaded()
    expect(screen.getByRole('button', { name: 'Export list (CSV)' })).toBeDisabled()
    writeSession(null)
    expect(downloadCsv).not.toHaveBeenCalled()
  })

  it('a role fixed to one environment sees a chip, not the environment filter', async () => {
    renderWithProviders(<CustomerList />, { role: 'envmgmt' })
    const table = await screen.findByRole('table', {}, { timeout: 8000 })
    expect(screen.queryByRole('combobox', { name: 'Environment' })).not.toBeInTheDocument()
    expect(screen.getByText(/Scoped to your environment:/)).toBeInTheDocument()
    // Only the environment of the role: Dubai (45% of the sample).
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows.length).toBeGreaterThan(0)
    for (const r of rows) expect(r).toHaveTextContent('Dubai')
  })

  it('speaks Arabic', async () => {
    renderWithProviders(<CustomerList />, { role: 'cxmgr', lang: 'ar' })
    expect(await screen.findByText('30 شخصاً', {}, { timeout: 8000 })).toBeInTheDocument()
    expect(screen.getByText('العملاء وما قالوه لنا')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'تصدير القائمة (CSV)' })).toBeInTheDocument()
  })
})
