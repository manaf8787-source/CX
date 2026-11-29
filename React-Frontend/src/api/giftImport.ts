import type { GiftState } from '../data/gifts'

/** 29 Nov: the screens' gift register in the server's shape for POST /gifts/import (an empty delivery day is null; the requester id is kept). */
export function giftImportBody(s: Partial<GiftState>) {
  return {
    items: (s.items ?? []).map((i) => ({ ...i, unitValue: i.unitValue ?? null, archived: !!i.archived })),
    moves: (s.moves ?? []).map((m) => ({ ...m, note: m.note ?? null })),
    gifts: (s.gifts ?? []).map((g) => ({ ...g, deliverOn: g.deliverOn || null, requestedById: g.requestedById ?? '', email: g.email ?? null })),
  }
}
