// @vitest-environment jsdom
// Gifts on the server (29 Nov): a team member proposes, the CX manager approves and picks the gift, the team member sends it to
// Administration, the stock goes down. Skipped unless PSICX_API=1. Run the seed first (it imports the sample register).
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

async function as(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const col = await import('./collections')
  await col.hydrateFromApi()
  const g = await import('../data/gifts')
  return { auth, g }
}

run('gifts on the server', () => {
  it('proposes, approves with a gift, sends, and takes it out of the stock', async () => {
    let s = await as('cx.team@psi.sample')
    const item = s.g.getGiftState().items.find((i) => !i.archived && s.g.available(s.g.getGiftState(), i.id) > 1)!
    expect(item).toBeTruthy()
    const before = s.g.available(s.g.getGiftState(), item.id)
    const p = s.g.proposeGift({ fullName: 'Integration Customer', reason: 'recovery', justification: 'Waited three weeks', requestedBy: 'Abeer' })
    await s.g.giftsSettled()
    expect(s.g.getGiftState().gifts.find((x) => x.id === p.id)?.status).toBe('pending')
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    s.g.decideGift(p.id, true, 'CX manager', 'Yes', item.id)
    await s.g.giftsSettled()
    expect(s.g.getGiftState().gifts.find((x) => x.id === p.id)).toMatchObject({ status: 'approved', itemId: item.id })
    await s.auth.signOutOfApi()

    s = await as('cx.team@psi.sample')
    const day = new Date(Date.now() + 3 * 86_400_000).toISOString().slice(0, 10)
    s.g.sendApproved(p.id, { fullName: 'Integration Customer', phone: '+971500000000', contactMethod: 'call', address: 'Reem Island', deliverOn: day, deliverWindow: '10:00–13:00', itemId: item.id, qty: 1 })
    await s.g.giftsSettled()
    const st = s.g.getGiftState()
    expect(st.gifts.find((x) => x.id === p.id)?.status).toBe('sent')
    expect(s.g.available(st, item.id)).toBe(before - 1)
    await s.auth.signOutOfApi()
  })

  it('30 Nov: the Super admin sets up an item and its stock; the CX team cannot', async () => {
    let s = await as('admin@psi.sample')
    const name = { en: `Dinner voucher ${Date.now()}`, ar: 'قسيمة عشاء' }
    s.g.saveItem({ name, kind: 'voucher', nature: { en: 'For two', ar: 'لشخصين' }, unitValue: 400, lowAt: 1 }, 10, 'Super admin')
    await s.g.giftsSettled()
    await s.auth.signOutOfApi()

    s = await as('admin@psi.sample')
    const item = s.g.getGiftState().items.find((i) => i.name.en === name.en)!
    expect(s.g.available(s.g.getGiftState(), item.id)).toBe(10)
    s.g.addStock(item.id, 5, 'Super admin', 'Delivery from the supplier')
    await s.g.giftsSettled()
    await s.auth.signOutOfApi()

    s = await as('cx.manager@psi.sample')
    expect(s.g.available(s.g.getGiftState(), item.id)).toBe(15)
    await s.auth.signOutOfApi()

    s = await as('cx.team@psi.sample')
    const { api } = await import('./client')
    await expect(api.post(`/gifts/items/${encodeURIComponent(item.id)}/stock`, { qty: 1, note: null })).rejects.toMatchObject({ status: 403 })
    await s.auth.signOutOfApi()
  })
})
