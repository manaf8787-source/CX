import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { preferReducedMotion, renderWithProviders } from '@/test/render'
import * as mock from '@/services/mockData'
import { campaignAuditStore } from '@/services/campaignAuditQueries'
import type { AiInterviewCampaign } from '@/types'
import CloseTheLoop from '@/pages/CloseTheLoop'

vi.setConfig({ testTimeout: 30_000 })

const T = { timeout: 10_000 }

beforeAll(() => preferReducedMotion())

/** A draft AI interview campaign, as the CX team creates one in Close the loop. */
let draft: AiInterviewCampaign
beforeEach(() => {
  campaignAuditStore.reset()
  const members = mock.MOCK_DETRACTOR_CALL_ITEMS.filter((i) => i.severity !== 'critical').slice(0, 3).map((i) => i.id)
  draft = { id: 'camp-ai-gate', name: { en: 'Gate test campaign', ar: 'حملة اختبار البوابة' }, segmentDescription: { en: 'Test segment', ar: 'شريحة اختبار' }, script: { en: 'Hello', ar: 'مرحباً' }, status: 'draft', memberIds: members }
  mock.MOCK_AI_CAMPAIGNS.push(draft)
})
afterEach(() => {
  mock.MOCK_AI_CAMPAIGNS.splice(mock.MOCK_AI_CAMPAIGNS.indexOf(draft), 1)
  campaignAuditStore.reset()
})

const gate = (sourceId: string) => screen.findByTestId(`campaign-gate-${sourceId}`, {}, T)
const startButton = (scope: HTMLElement) => within(scope).getByRole('button', { name: 'Start campaign' })

// 23 Nov (owner): there is no clearance before a run any more; the Internal Audit and Marketing Lead audits the results after the run
// (Marketing campaigns page). The start and finish buttons stay on Close the loop, the one place that runs a campaign; Personas no longer
// carries them.
describe('starting and finishing an AI interview campaign on Close the loop', () => {
  it('a new campaign starts at once for the CX team, no clearance asked, and can be marked finished', async () => {
    const user = userEvent.setup()
    renderWithProviders(<CloseTheLoop />, { role: 'cxteam', route: '/close-the-loop' })
    const g = await gate('camp-ai-gate')
    expect(g).toHaveAttribute('data-stage', 'before')
    expect(within(g).queryByText('Waiting for clearance')).not.toBeInTheDocument()
    expect(startButton(g)).not.toHaveAttribute('aria-disabled')
    await user.click(startButton(g))
    await waitFor(() => expect(g).toHaveAttribute('data-stage', 'running'), T)
    expect(draft.status).toBe('running')
    // the page's own status badge follows the campaign (the gate does not repeat it)
    await waitFor(() => expect(within(g.closest('li')!).getByText('Running')).toBeInTheDocument(), T)
    expect(within(g.closest('li')!).queryByText('Draft')).not.toBeInTheDocument()
    await user.click(within(g).getByRole('button', { name: 'Mark as finished' }))
    await waitFor(() => expect(g).toHaveAttribute('data-stage', 'after'), T)
    expect(draft.status).toBe('closed')
  })

  it('the campaign that already runs in the sample offers "Mark as finished" only', async () => {
    renderWithProviders(<CloseTheLoop />, { role: 'cxmgr', route: '/close-the-loop' })
    const g = await gate(mock.MOCK_AI_CAMPAIGNS[0].id)
    expect(g).toHaveAttribute('data-stage', 'running')
    expect(within(g).queryByRole('button', { name: 'Start campaign' })).not.toBeInTheDocument()
    expect(within(g).getByRole('button', { name: 'Mark as finished' })).toBeInTheDocument()
  })

  it('creating a campaign in the dialog still works, and the new campaign can be started', async () => {
    const user = userEvent.setup()
    renderWithProviders(<CloseTheLoop />, { role: 'cxmgr', route: '/close-the-loop' })
    await gate('camp-ai-gate')
    await user.click(await screen.findByRole('button', { name: /Create campaign/ }, T))
    const dialog = await screen.findByRole('dialog', {}, T)
    await user.type(within(dialog).getByLabelText('Name'), 'Made in the dialog')
    await user.type(within(dialog).getByLabelText('Segment'), 'Medium detractors')
    await user.type(within(dialog).getByLabelText('Script (English)'), 'Hello, a short call about your experience.')
    await user.type(within(dialog).getByLabelText('Script (Arabic)'), 'مرحباً، مكالمة قصيرة عن تجربتك.')
    const boxes = within(dialog).getAllByRole('checkbox')
    await user.click(boxes[0])
    await user.click(within(dialog).getByRole('button', { name: 'Create campaign' }))
    // the repository call takes a moment before the campaign exists
    await waitFor(() => expect(mock.MOCK_AI_CAMPAIGNS.some((c) => c.name.en === 'Made in the dialog')).toBe(true), T)
    const created = mock.MOCK_AI_CAMPAIGNS.find((c) => c.name.en === 'Made in the dialog')
    try {
      expect(created!.status).toBe('draft')
      const g = await gate(created!.id)
      expect(g).toHaveAttribute('data-stage', 'before')
      expect(startButton(g)).not.toHaveAttribute('aria-disabled')
    } finally {
      if (created) mock.MOCK_AI_CAMPAIGNS.splice(mock.MOCK_AI_CAMPAIGNS.indexOf(created), 1)
    }
  })

  it('speaks Arabic', async () => {
    renderWithProviders(<CloseTheLoop />, { role: 'cxmgr', lang: 'ar', route: '/close-the-loop' })
    const g = await gate('camp-ai-gate')
    expect(within(g).getByRole('button', { name: 'ابدأ الحملة' })).toBeInTheDocument()
  })
})
