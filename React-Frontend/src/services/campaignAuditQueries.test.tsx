import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, waitFor } from '@testing-library/react'
import { renderHookWithProviders } from '@/test/render'
import * as mock from '@/services/mockData'
import { CHECK_IDS } from '@/data/campaignAudit'
import type { RoleId } from '@/types'
import { useBriefInputs, useInbox } from './queriesV40'
import { CampaignAuditError } from './mockCampaignAudit'
import {
  campaignAuditStore,
  useCampaignAudit,
  useCampaignAuditSummary,
  useCampaignGate,
  useFinishCampaign,
  useSetCampaignCheck,
  useSetCampaignVerdict,
  useStartCampaign,
} from './campaignAuditQueries'

vi.setConfig({ testTimeout: 20_000 })

const T = { timeout: 8000 }

beforeEach(() => campaignAuditStore.reset())
afterEach(() => campaignAuditStore.reset())

/** The audit hooks together, signed in as `role`. */
function audit(role: RoleId) {
  return renderHookWithProviders(
    () => ({ list: useCampaignAudit(), check: useSetCampaignCheck(), verdict: useSetCampaignVerdict(), start: useStartCampaign(), finish: useFinishCampaign() }),
    { role },
  )
}


const passAll = async (h: ReturnType<typeof audit>, id: string) => {
  for (const check of CHECK_IDS) await act(() => h.result.current.check.mutateAsync({ id, check, value: true }))
}

describe('campaign audit hooks (v42.1 F33)', () => {
  it('lists every campaign: one per persona and the AI interview campaigns', async () => {
    const h = audit('auditmkt')
    await waitFor(() => expect(h.result.current.list.data).toBeDefined(), T)
    const ids = h.result.current.list.data!.map((c) => c.id)
    expect(ids).toEqual(['MC-101', 'MC-102', 'MC-103', 'MC-104', 'MC-105', 'MC-106', ...mock.MOCK_AI_CAMPAIGNS.map((c) => c.id)])
  })

  it('keeps the marks and the verdict in the register, so they survive leaving the page and coming back', async () => {
    const first = audit('auditmkt')
    await waitFor(() => expect(first.result.current.list.data).toBeDefined(), T)
    await act(() => first.result.current.check.mutateAsync({ id: 'MC-103', check: 'msg', value: false }))
    // the cache is told at once; the observer renders on the next tick
    await waitFor(() => expect(first.result.current.list.data!.find((c) => c.id === 'MC-103')!.checks).toEqual({ msg: false }), T)
    await act(() => first.result.current.verdict.mutateAsync({ id: 'MC-103', verdict: 'back' }))
    first.unmount()
    // a new mount (another page visit, another query client) reads the same register
    const again = audit('marketing')
    await waitFor(() => expect(again.result.current.list.data).toBeDefined(), T)
    expect(again.result.current.list.data!.find((c) => c.id === 'MC-103')).toMatchObject({ clearance: 'sent_back', failed: ['msg'], verdict: 'back' })
  })

  it('refuses a role that may only read', async () => {
    const h = audit('marketing')
    await waitFor(() => expect(h.result.current.list.data).toBeDefined(), T)
    const err = await act(() => h.result.current.check.mutateAsync({ id: 'MC-103', check: 'people', value: true }).catch((e: unknown) => e))
    expect(err).toBeInstanceOf(CampaignAuditError)
    expect((err as CampaignAuditError).code).toBe('not_allowed')
    expect(campaignAuditStore.list().find((c) => c.id === 'MC-103')!.checks).toEqual({})
  })

  // 22 Nov (owner): the campaign audit is the Internal Audit and Marketing Lead's, not CX's
  it('the CX manager may not mark a check', async () => {
    const h = audit('cxmgr')
    await waitFor(() => expect(h.result.current.list.data).toBeDefined(), T)
    const err = await act(() => h.result.current.check.mutateAsync({ id: 'MC-104', check: 'proj', value: true }).catch((e: unknown) => e))
    expect((err as CampaignAuditError).code).toBe('not_allowed')
    expect(campaignAuditStore.list().find((c) => c.id === 'MC-104')!.checks).toEqual({})
  })

  // 23 Nov (owner): no clearance before a run; the audit is after it
  it('through the hooks a campaign starts without a clearance, and finishing puts it after the run', async () => {
    const h = audit('marketing')
    await waitFor(() => expect(h.result.current.list.data).toBeDefined(), T)
    const started = await act(() => h.result.current.start.mutateAsync({ id: 'MC-103' }))
    expect(started).toMatchObject({ stage: 'running', clearance: 'waiting' })
    await waitFor(() => expect(h.result.current.list.data!.find((c) => c.id === 'MC-103')!.stage).toBe('running'), T)
    const done = await act(() => h.result.current.finish.mutateAsync({ id: 'MC-103' }))
    expect(done.stage).toBe('after')
  })

  it('starting an AI interview campaign sets its own status in Close the loop, and finishing closes it', async () => {
    const created = { id: 'camp-ai-hook', name: { en: 'Hook', ar: 'خطاف' }, segmentDescription: { en: 'S', ar: 'ش' }, script: { en: 's', ar: 'ص' }, status: 'draft' as const, memberIds: ['a', 'b'] }
    mock.MOCK_AI_CAMPAIGNS.push(created)
    try {
      const h = audit('cxteam')
      await waitFor(() => expect(h.result.current.list.data?.some((c) => c.id === 'camp-ai-hook')).toBe(true), T)
      expect(created.status).toBe('draft')
      await act(() => h.result.current.start.mutateAsync({ id: 'camp-ai-hook' }))
      expect(created.status).toBe('running')
      await act(() => h.result.current.finish.mutateAsync({ id: 'camp-ai-hook' }))
      expect(created.status).toBe('closed')
    } finally {
      mock.MOCK_AI_CAMPAIGNS.splice(mock.MOCK_AI_CAMPAIGNS.indexOf(created), 1)
    }
  })

  it('reads one campaign by its source id (the persona id, the AI campaign id)', async () => {
    const h = renderHookWithProviders(() => ({ persona: useCampaignGate(mock.MOCK_PERSONAS[2].id), ai: useCampaignGate(mock.MOCK_AI_CAMPAIGNS[0].id), none: useCampaignGate(undefined) }), { role: 'cxmgr' })
    await waitFor(() => expect(h.result.current.persona.campaign).toBeDefined(), T)
    expect(h.result.current.persona.campaign).toMatchObject({ id: 'MC-103', clearance: 'waiting' })
    expect(h.result.current.ai.campaign).toMatchObject({ kind: 'ai', stage: 'running', clearance: 'cleared' })
    expect(h.result.current.none.campaign).toBeUndefined()
  })

  it('the summary only loads when asked, and counts what waits and finished', async () => {
    const off = renderHookWithProviders(() => useCampaignAuditSummary({ enabled: false }), { role: 'cxmgr' })
    expect(off.result.current.data).toBeUndefined()
    expect(off.result.current.isLoading).toBe(false)
    const on = renderHookWithProviders(() => useCampaignAuditSummary(), { role: 'auditmkt' })
    await waitFor(() => expect(on.result.current.data).toBeDefined(), T)
    expect(on.result.current.data).toMatchObject({ waiting: 2, finished: 2, running: 3 })
  })
})

describe('the audit lead’s inbox (23 Nov: after the run only)', () => {
  it('has the "Audit after the run" row from the marketing campaigns, not a "Clear or send back" row', async () => {
    const h = renderHookWithProviders(() => ({ inbox: useInbox(), brief: useBriefInputs() }), { role: 'auditmkt' })
    await waitFor(() => expect(h.result.current.inbox.data).toBeDefined(), T)
    await waitFor(() => expect(h.result.current.brief.data).toBeDefined(), T)
    expect(h.result.current.inbox.data!.some((i) => i.kind === 'caud')).toBe(false)
    expect(h.result.current.inbox.data!.find((i) => i.kind === 'caud2')?.text.en).toMatch(/^Audit after the run: /)
  })

  it('no other role gets the rows or the brief input', async () => {
    const h = renderHookWithProviders(() => ({ inbox: useInbox(), brief: useBriefInputs() }), { role: 'cxmgr' })
    await waitFor(() => expect(h.result.current.inbox.data).toBeDefined(), T)
    await waitFor(() => expect(h.result.current.brief.data).toBeDefined(), T)
    expect(h.result.current.inbox.data!.some((i) => i.kind === 'caud' || i.kind === 'caud2')).toBe(false)
    expect(h.result.current.brief.data!.campaigns).toBeUndefined()
  })
})
