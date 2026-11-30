// One-time move of what a database kept as collections before 29 Nov: corrective actions and investigations go into the fix engine
// (ids, statuses and history kept); the rules, the escalation matrix and the CRM mapping become versioned settings. Skipped unless PSICX_MIGRATE=1. Start the API, then:
//   PSICX_MIGRATE=1 VITE_API_URL=http://localhost:5209 npx vitest run -c vitest.api.config.ts --mode apitest migrate-fixes
// The engine refuses a second run (it imports into an empty engine only), so running it twice changes nothing.
// A setting that was never saved from a screen is not moved: the screens and the server both use their defaults until the first save
// (30 Nov: the server's default HR stage map is now the same as the HR page's). Add PSICX_GIFT_SAMPLE=1 to load the sample gift register
// when no register was kept.
import { describe, expect, it } from 'vitest'
import { api, ApiError } from './client'
import { signInWith, signOutOfApi } from './auth'
import { SETTING_OF, toSetting, type CollectionDoc } from './collections'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_MIGRATE === '1' ? describe : describe.skip

run('move corrective actions and investigations into the fix engine', () => {
  it('imports the collections once', async () => {
    await signInWith('cx.manager@psi.sample')
    const read = (name: string) =>
      api.get<CollectionDoc>(`/collections/${name}`).then(
        (d) => (Array.isArray(d.value) ? d.value : []),
        (e: ApiError) => {
          if (e.status === 404) return []
          throw e
        },
      )
    const fixes = await read('corrective-actions')
    const investigations = await read('investigations')
    const before = (await api.get<unknown[]>('/fixes')).length
    if (before === 0) await api.post('/fixes/import', { fixes, investigations })
    const after = await api.get<{ id: string }[]>('/fixes')
    expect(after.length).toBeGreaterThanOrEqual(Math.min(fixes.length, 1))
    console.log(before === 0 ? `moved ${fixes.length} fixes and ${investigations.length} investigations into the engine` : `the engine already held ${before} fixes: nothing moved`)

    // 29 Nov: the rules, the escalation matrix and the CRM mapping become versioned settings (version 1 = what the screens kept)
    // (29 Nov evening: also the call survey rule, agent settings, reply library, BrightCall mapping and campaign links; the HR stage map
    // is the HR director's, moved below)
    const moveSettings = async (only: (key: string) => boolean) => {
      for (const [name, key] of Object.entries(SETTING_OF)) {
        if (!only(key)) continue
        const has = await api.get(`/settings/${key}`).then(
          () => true,
          () => false,
        )
        const kept = await api.get<CollectionDoc>(`/collections/${name}`).catch(() => undefined)
        if (!has && kept?.value)
          await api
            .put(`/settings/${key}`, { value: toSetting(key, kept.value), expectedVersion: 0, note: 'Moved from the screens (29 Nov)' })
            .then(
              () => console.log(`moved ${name} to the setting ${key}`),
              (e: ApiError) => console.log(`${name} not moved: ${e.message}`),
            )
      }
    }
    await moveSettings((k) => k !== 'hr_stage_map' && k !== 'integrations')
    // 29 Nov: the survey answers the screens built from the stored survey rows (voc-detail) move to /surveys/responses, once
    if ((await api.get<unknown[]>('/surveys/responses')).length === 0) {
      const voc = await read('voc-detail')
      if (voc.length) {
        const { buildSurveyResponses } = await import('../services/surveyResponses')
        const { answerToServer } = await import('./surveyAnswers')
        const rows = buildSurveyResponses(voc as Parameters<typeof buildSurveyResponses>[0]).map(answerToServer)
        await api.post('/surveys/responses/import', { responses: rows }).then(
          () => console.log(`moved ${rows.length} survey answers`),
          (e: ApiError) => console.log(`survey answers not moved: ${e.message}`),
        )
      }
    }
    // 29 Nov: the weekly sample kept as a collection (with its verdicts) becomes this week's sample on the server, when the week is empty
    {
      const week = await api.get<{ items: unknown[] }>('/weekly-sample')
      const rows = await read('weekly-sample')
      if (week.items.length === 0 && rows.length)
        await api.post('/weekly-sample/import', { items: rows }).then(
          () => console.log(`moved ${rows.length} weekly sample rows`),
          (e: ApiError) => console.log(`weekly sample not moved: ${e.message}`),
        )
    }
    // 29 Nov: the close-the-loop call list kept as a collection moves to /close-the-loop, once (attempts, interviews, re-surveys kept)
    if ((await api.get<unknown[]>('/close-the-loop')).length === 0) {
      const rows = await read('detractor-call-items')
      if (rows.length)
        await api.post('/close-the-loop/import', { items: rows }).then(
          () => console.log(`moved ${rows.length} close-the-loop rows`),
          (e: ApiError) => console.log(`close-the-loop list not moved: ${e.message}`),
        )
    }
    // 30 Nov: who calls whom, kept as the collection store-callassignments, becomes the assignment of each open row on the server (given
    // again by the CX manager: the server checks the person is an active CX team member not on leave). Rows that already have one keep it.
    {
      const kept = await api.get<CollectionDoc>('/collections/store-callassignments').catch(() => undefined)
      const map = (kept?.value ?? {}) as Record<string, { userId: string; note?: string }>
      const rows = await api.get<{ id: string; status: string; outcome?: string | null; assignment?: unknown }[]>('/close-the-loop')
      let moved = 0
      for (const r of rows) {
        const a = map[r.id]
        if (!a || r.assignment || r.status === 'done' || r.outcome) continue
        await api.post(`/close-the-loop/${encodeURIComponent(r.id)}/assign`, { userId: a.userId, note: a.note ?? null }).then(
          () => moved++,
          (e: ApiError) => console.log(`${r.id} not given to ${a.userId}: ${e.message}`),
        )
      }
      if (Object.keys(map).length) console.log(`gave ${moved} close-the-loop rows to the people the screens had`)
    }
    // 29 Nov: the gift register kept as the collection store-gifts moves to /gifts, once (ids kept)
    const giftsKept = await api.get<CollectionDoc>('/collections/store-gifts').catch(() => undefined)
    const { giftImportBody } = await import('./giftImport')
    if (giftsKept?.value) {
      await api.post('/gifts/import', giftImportBody(giftsKept.value as Parameters<typeof giftImportBody>[0])).then(
        () => console.log('moved the gift register to /gifts'),
        (e: ApiError) => console.log(`gift register not moved: ${e.message}`),
      )
    } else if (env?.PSICX_GIFT_SAMPLE === '1') {
      // 30 Nov: nothing was ever saved from the screens, and in API mode the Gifts page reads the server only, so it is empty. With
      // PSICX_GIFT_SAMPLE=1 the sample register (items, stock, requests) is loaded instead; the server refuses it once it holds anything.
      const { GIFT_SAMPLE } = await import('../data/gifts')
      await api.post('/gifts/import', giftImportBody(GIFT_SAMPLE)).then(
        () => console.log('loaded the sample gift register into /gifts'),
        (e: ApiError) => console.log(`sample gift register not loaded: ${e.message}`),
      )
    } else console.log('no gift register kept on the screens: /gifts stays as it is (PSICX_GIFT_SAMPLE=1 loads the sample)')
    // 29 Nov: the mystery shopper cases (decisions, HR referrals and L&D plans kept) move to /ms/cases, once
    const cases = await read('shopper-cases')
    const onServerCases = (await api.get<unknown[]>('/ms/cases')).length
    if (onServerCases === 0 && cases.length) await api.post('/ms/cases/import', { cases })
    console.log(onServerCases === 0 ? `moved ${cases.length} mystery shopper cases` : `the server already held mystery shopper cases: nothing moved`)
    // 30 Nov: the visits the screens kept (ms-assignments) move to /ms/assignments, ids kept. The server skips a row whose checklist is
    // not on the server or whose id it already holds, and lists the rows with no environment for the CX manager to fix.
    const visits = (await read('ms-assignments')) as { id: string; checklistId: string; scenarioId?: string; shopperId: string; dueAt: string; delivery?: string; sentAt?: string; status?: string; score?: number; envId?: string; product?: string; branchId?: string }[]
    if (visits.length) {
      const rep = await api.post<{ imported: number; skipped: number; missingEnvironment: string[] }>(
        '/ms/assignments/import',
        visits.map((v) => ({
          id: v.id, checklistId: v.checklistId, scenarioId: v.scenarioId || null, shopperId: v.shopperId, dueAt: v.dueAt, delivery: v.delivery ?? null,
          sentAt: v.sentAt ?? null, status: v.status ?? null, score: v.score ?? null, envId: v.envId ?? null, product: v.product ?? null, branchId: v.branchId ?? null,
        })),
      )
      console.log(`mystery shopper visits: moved ${rep.imported}, skipped ${rep.skipped}` + (rep.missingEnvironment.length ? `; without an environment (fix the place): ${rep.missingEnvironment.join(', ')}` : ''))
    } else console.log('no mystery shopper visits kept on the screens: nothing moved')
    // 29 Nov: checklists and scenarios built in the portal move to /ms, keeping their ids. Published ones are published again (the
    // server checks them); drafts, sent back and waiting ones arrive as drafts; replaced (retired) versions are not moved.
    const { checklistInput } = await import('../data/msBuilder')
    const builder = await api.get<CollectionDoc>('/collections/store-msbuilder').catch(() => undefined)
    const bv = (builder?.value ?? {}) as { checklists?: Parameters<typeof checklistInput>[0][]; scenarios?: { id: string; title: { en: string; ar: string }; tests: { en: string; ar: string }; channel: string; status: string }[] }
    const haveCl = new Set((await api.get<{ id: string }[]>('/ms/checklists')).map((x) => x.id))
    const haveSc = new Set((await api.get<{ id: string }[]>('/ms/scenarios')).map((x) => x.id))
    const notes: string[] = []
    let movedCl = 0
    for (const c of [...(bv.checklists ?? [])].sort((a, b) => a.version - b.version)) {
      if (haveCl.has(c.id) || c.status === 'retired') continue
      await api.post(`/ms/checklists?id=${encodeURIComponent(c.id)}`, checklistInput(c))
      movedCl++
      if (c.status === 'published') await api.post(`/ms/checklists/${encodeURIComponent(c.id)}/publish`).catch((e: ApiError) => notes.push(`${c.id} stays a draft: ${e.message}`))
    }
    let movedSc = 0
    for (const x of bv.scenarios ?? []) {
      if (haveSc.has(x.id)) continue
      await api.post(`/ms/scenarios?id=${encodeURIComponent(x.id)}`, { titleEn: x.title.en, titleAr: x.title.ar, testsEn: x.tests.en, testsAr: x.tests.ar, channel: x.channel })
      movedSc++
      if (x.status === 'published') await api.post(`/ms/scenarios/${encodeURIComponent(x.id)}/publish`).catch((e: ApiError) => notes.push(`${x.id} stays a draft: ${e.message}`))
    }
    console.log(`moved ${movedCl} checklists and ${movedSc} scenarios to /ms${notes.length ? `; ${notes.join('; ')}` : ''}`)
    await signOutOfApi()

    await signInWith('hr.director@psi.sample')
    await moveSettings((k) => k === 'hr_stage_map')
    // 30 Nov: SLA rules the HR page kept as the collection store-hrslarules go to /hr/sla/rules (a default changed: edited in place;
    // a rule added on the screen: added, the server gives it a new id). The server starts with the eleven defaults.
    {
      const kept = await api.get<CollectionDoc>('/collections/store-hrslarules').catch(() => undefined)
      const screen = (Array.isArray(kept?.value) ? kept!.value : []) as { id: string; name: { en: string; ar: string } }[]
      if (screen.length) {
        const { slaRuleFromServer } = await import('../data/hrSla')
        type Server = Parameters<typeof slaRuleFromServer>[0]
        const server = new Map((await api.get<Server[]>('/hr/sla/rules')).map((r) => [r.id, r]))
        let changed = 0
        for (const r of screen as unknown as (ReturnType<typeof slaRuleFromServer> & { id: string })[]) {
          const body = {
            nameEn: r.name.en, nameAr: r.name.ar || r.name.en, area: r.area, startEvent: r.startEvent, endEvent: r.endEvent, target: r.target, unit: r.unit,
            warnPct: r.warnPct, envs: r.envs, requestTypes: r.area === 'requests' ? r.requestTypes : [], active: r.active,
          }
          const now = server.get(r.id)
          const same = (k: keyof typeof body) => JSON.stringify(body[k]) === JSON.stringify((now as unknown as Record<string, unknown>)[k])
          if (now && (Object.keys(body) as (keyof typeof body)[]).every(same)) continue
          await (now ? api.put(`/hr/sla/rules/${encodeURIComponent(r.id)}`, body) : api.post('/hr/sla/rules', body)).then(
            () => changed++,
            (e: ApiError) => console.log(`SLA rule ${r.id} not moved: ${e.message}`),
          )
        }
        console.log(`moved ${changed} HR SLA rules from the screens`)
      }
    }
    await signOutOfApi()

    // 29 Nov: custom roles saved by the Users screen move to /custom-roles, keeping their ids (people given them keep pointing at them).
    // The Super admin moves them, because only the Super admin may move a role that opens administration screens.
    await signInWith('admin@psi.sample')
    const kept = await api.get<CollectionDoc>('/collections/store-customroles').catch(() => undefined)
    const savedRoles = (Array.isArray(kept?.value) ? kept!.value : []) as { id: string; name: string; screens: Record<string, string> }[]
    const onServer = new Set((await api.get<{ id: string }[]>('/custom-roles')).map((r) => r.id))
    let moved = 0
    for (const r of savedRoles) {
      if (onServer.has(r.id)) continue
      await api.post('/custom-roles', { id: r.id, name: r.name, screens: r.screens })
      moved++
    }
    console.log(`moved ${moved} custom roles (${savedRoles.length - moved} were already on the server)`)
    // 30 Nov: the integrations list is the Super admin's and the Admin's setting
    await moveSettings((k) => k === 'integrations')
    await signOutOfApi()
  })
})
