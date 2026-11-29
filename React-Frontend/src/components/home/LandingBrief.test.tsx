import { beforeAll, describe, expect, it } from 'vitest'
import { screen, within } from '@testing-library/react'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import { canAccessPath } from '@/auth/access'
import { ROLE_DEFS } from '@/data/roles'
import Ld from '@/pages/settings/Ld'
import HrTeamPerf from '@/pages/settings/HrTeamPerf'
import OverviewPage from '@/pages/OverviewPage'
import ActionsLayout from '@/pages/actions/ActionsLayout'
import { LandingBrief } from './LandingBrief'

beforeAll(() => preferReducedMotion())

const T = { timeout: 8000 }
// 26 Nov (owner): the brief is "your day in N numbers", one tile each, in a list named "Daily brief"
const tiles = () => screen.findByRole('list', { name: 'Daily brief' }, T)
const noBrief = () => expect(screen.queryByRole('list', { name: 'Daily brief' })).not.toBeInTheDocument()
const tileOf = (list: HTMLElement, label: string) => within(list).getAllByRole('listitem').find((li) => li.textContent?.startsWith(label))

describe('Daily brief on the landing pages of the roles that land outside Home (v40 F09, F35)', () => {
  // the CX team and the HR officer land on their inbox, the two admin roles on Users (19 to 26 Nov); the four with a landing brief stay
  it('lists the roles that land outside Home', () => {
    const outside = ROLE_DEFS.filter((r) => r.home !== '/home').map((r) => `${r.id}:${r.home}`)
    expect(outside.sort()).toEqual([
      'admin:/admin/users',
      'auditmkt:/overview',
      'cxteam:/inbox',
      'hrmgr:/settings/hr-team',
      'hrofficer:/inbox',
      'hrspec:/actions',
      'ld:/settings/ld',
      'shopper:/settings/mystery-shopper',
      'useradmin:/admin/users',
    ])
  })

  it('shows only to the roles it is given', async () => {
    const { unmount } = renderWithProviders(<LandingBrief roles={['ld']} />, { role: 'ld' })
    await tiles()
    unmount()
    renderWithProviders(<LandingBrief roles={['ld']} />, { role: 'cxmgr' })
    noBrief()
  })

  it('L&D: at the top of the L&D page, with its training-gap number', async () => {
    renderWithProviders(<Ld />, { role: 'ld', route: '/settings/ld' })
    const list = await tiles()
    expect(list.compareDocumentPosition(await screen.findByText('Training-gap actions', {}, T)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(tileOf(list, 'With L&D now')).toHaveTextContent(/training-gap fix/)
  })

  it('the HR director: on the HR team page, HR’s own numbers (24 Nov), each opening its HR tab', async () => {
    renderWithProviders(<HrTeamPerf />, { role: 'hrmgr', route: '/settings/hr-team' })
    const list = await tiles()
    expect(canAccessPath('hrmgr', '/overview')).toBe(false)
    const hrefs = within(list).getAllByRole('link').map((a) => a.getAttribute('href'))
    expect(hrefs.every((h) => h!.startsWith('/settings/hr-team'))).toBe(true)
    expect(tileOf(list, 'Conduct notes')).toBeDefined()
    expect(within(list).queryByText(/^NPS/)).not.toBeInTheDocument()
  })

  it('the Internal Audit and Marketing Lead: on the Overview, every link filtered by what the role can open', async () => {
    renderWithProviders(<OverviewPage />, { role: 'auditmkt', route: '/overview' })
    const list = await tiles()
    for (const a of within(list).queryAllByRole('link')) expect(canAccessPath('auditmkt', new URL(a.getAttribute('href')!, 'http://x').pathname)).toBe(true)
    expect(tileOf(list, 'Weekly sample to read')).toBeDefined()
  })

  it('the HR specialist: on the fixes tab (the landing page of Actions), with the conduct number; not on the other tabs', async () => {
    const { unmount } = renderWithProviders(<ActionsLayout />, { role: 'hrspec', route: '/actions/corrective' })
    const list = await tiles()
    expect(tileOf(list, 'Conduct notes')).toBeDefined()
    // NPS is plain text: this role cannot open the Overview
    expect(within(tileOf(list, 'NPS · PSI Real Estate')!).queryByRole('link')).not.toBeInTheDocument()
    unmount()
    renderWithProviders(<ActionsLayout />, { role: 'hrspec', route: '/actions/signals' })
    noBrief()
  })

  it('the CX manager sees no second brief on these pages (it is on their Home)', async () => {
    renderWithProviders(<ActionsLayout />, { role: 'cxmgr', route: '/actions/corrective' })
    await screen.findByText('Problems and fixes', {}, T)
    noBrief()
  })
})
