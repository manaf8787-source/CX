// @vitest-environment jsdom
// 29 Nov: what the server sends fits the types the screens are written against. For every list the portal reads when it opens, this
// test takes the server's answer, puts it through the same conversion the portal uses (dropping nulls, checklistFromServer, ...),
// writes it into a TypeScript file as `const x: TheScreensType = <the data>`, and runs the TypeScript compiler on it. A field the
// screens need that the server does not send, a number sent as text, or a status the screens do not know fails here with the
// compiler's message. Extra fields the screens ignore are allowed. Skipped unless PSICX_API=1. Run the seed first, so the lists are not empty.
import { spawnSync } from 'node:child_process'
import { mkdirSync, writeFileSync } from 'node:fs'
import path from 'node:path'
import { describe, expect, it, vi } from 'vitest'

const env = (globalThis as { process?: { env: Record<string, string | undefined> } }).process?.env
const run = env?.PSICX_API === '1' ? describe : describe.skip

const ROOT = path.resolve(import.meta.dirname, '../..')
const OUT_DIR = path.join(ROOT, 'node_modules/.cache/contract')

/** One check: the name of the constant, the screens' type, and the value after the portal's own conversion. */
interface Sample {
  name: string
  type: string
  value: unknown
}

const dropNulls = (o: object) => Object.fromEntries(Object.entries(o).filter(([, v]) => v !== null))

async function signIn(email: string) {
  vi.resetModules()
  sessionStorage.clear()
  const auth = await import('./auth')
  await auth.signInWith(email)
  const { api } = await import('./client')
  return { auth, api }
}

/** At most this many rows of each list (spread over the list), so the file stays small enough to check quickly. */
const MAX_ROWS = 150
const spread = (v: unknown) => {
  if (!Array.isArray(v) || v.length <= MAX_ROWS) return v
  const step = v.length / MAX_ROWS
  return Array.from({ length: MAX_ROWS }, (_, k) => v[Math.floor(k * step)])
}

/**
 * The file the compiler checks, and the first line of each constant (to name the list in an error). `const x: T = data` keeps each
 * status as its literal text (`as const`), Mutable<> drops the readonly that adds, and assigning the result to T needs every field T needs
 * with the right kind of value while letting extra fields through.
 */
function sourceOf(samples: Sample[]): { text: string; starts: { line: number; name: string }[] } {
  const lines = [
    '/* Written by src/api/contract.integration.test.ts: the server\'s answers, as the portal holds them. Do not edit. */',
    "import type { ApiUser } from '@/api/auth'",
    "import type { CollectionDoc } from '@/api/collections'",
    "import type { ServerAnswer } from '@/api/surveyAnswers'",
    "import type { SurveyResponse } from '@/services/surveyResponses'",
    "import type { CorrectiveAction, DetractorCallItem, Investigation, Pattern, ShopperCase, Signal, SupervisorTest, WeeklySampleItem } from '@/types'",
    "import type { BuiltChecklist, BuiltScenario, ServerChecklist, ServerScenario } from '@/data/msBuilder'",
    "import type { ContactPolicy, ServerPolicy } from '@/data/contactPolicy'",
    "import type { GiftState } from '@/data/gifts'",
    "import type { CustomRole } from '@/data/customRoles'",
    "import type { AuditEntry } from '@/data/auditLog'",
    "import type { Notification } from '@/components/layout/NotificationBell'",
    'type Mutable<T> = T extends readonly (infer U)[] ? Mutable<U>[] : T extends object ? { -readonly [K in keyof T]: Mutable<T[K]> } : T',
    '',
  ]
  const starts: { line: number; name: string }[] = []
  for (const s of samples) {
    starts.push({ line: lines.join('\n').split('\n').length + 1, name: s.name })
    lines.push(`const ${s.name}Data = ${JSON.stringify(spread(s.value) ?? null, null, 1)} as const`)
    lines.push(`export const ${s.name}: ${s.type} = ${s.name}Data as unknown as Mutable<typeof ${s.name}Data>`)
    lines.push('')
  }
  return { text: lines.join('\n'), starts }
}

run('the server\'s answers fit the screens\' types', () => {
  it('every list the portal reads type-checks after the portal\'s conversion', async () => {
    const samples: Sample[] = []
    const add = (name: string, type: string, value: unknown) => samples.push({ name, type, value })
    const empty: string[] = []
    const list = async <T,>(name: string, p: Promise<T[]>): Promise<T[]> => {
      const v = await p
      if (!v.length) empty.push(name)
      return v
    }

    // the CX manager sees the operational lists
    let s = await signIn('cx.manager@psi.sample')
    const { stripNulls } = await import('./fixes')
    const { answerFromServer } = await import('./surveyAnswers')
    const { checklistFromServer, scenarioFromServer } = await import('../data/msBuilder')
    const { policyFromServer } = await import('../data/contactPolicy')
    const { giftStateFromServer } = await import('../data/gifts')

    add('me', 'ApiUser', await s.api.get('/auth/me'))
    add('collections', 'CollectionDoc[]', (await list('collections', s.api.get<object[]>('/collections'))).slice(0, 3))
    add('signals', 'Signal[]', (await list('signals', s.api.get<object[]>('/signals'))).map(dropNulls))
    const { listPatterns } = await import('./reads')
    add('patterns', 'Pattern[]', await list('patterns', listPatterns('all')))
    add('fixes', 'CorrectiveAction[]', (await list('fixes', s.api.get<object[]>('/fixes'))).map(stripNulls))
    add('investigations', 'Investigation[]', (await list('investigations', s.api.get<object[]>('/investigations'))).map(stripNulls))
    add('shopperCases', 'ShopperCase[]', (await list('ms/cases', s.api.get<object[]>('/ms/cases'))).map(stripNulls))
    const checklists = await list('ms/checklists', s.api.get<never[]>('/ms/checklists'))
    add('checklistsWire', 'ServerChecklist[]', checklists)
    add('checklists', 'BuiltChecklist[]', checklists.map(checklistFromServer))
    const scenarios = await list('ms/scenarios', s.api.get<never[]>('/ms/scenarios'))
    add('scenariosWire', 'ServerScenario[]', scenarios)
    add('scenarios', 'BuiltScenario[]', scenarios.map(scenarioFromServer))
    const policy = await s.api.get<never>('/surveys/contact-policy')
    add('policyWire', 'ServerPolicy', policy)
    add('policy', 'ContactPolicy', policyFromServer(policy))
    add('gifts', 'GiftState', giftStateFromServer(await s.api.get('/gifts/state')))
    const ws = await s.api.get<{ items: { verdict?: boolean | null }[]; tests: unknown[] }>('/weekly-sample')
    if (!ws.items.length) empty.push('weekly-sample')
    add('weeklySample', 'WeeklySampleItem[]', ws.items.map((i) => ({ ...dropNulls(i), verdict: i.verdict ?? null })))
    add('supervisorTests', 'SupervisorTest[]', ws.tests)
    add('closeLoop', 'DetractorCallItem[]', (await list('close-the-loop', s.api.get<object[]>('/close-the-loop'))).map(stripNulls))
    const answers = await list('surveys/responses', s.api.get<never[]>('/surveys/responses'))
    add('answersWire', 'ServerAnswer[]', answers)
    add('answers', 'SurveyResponse[]', answers.map(answerFromServer))
    add('notifications', '{ unread: number; items: Notification[] }', await s.api.get('/notifications'))
    add('myRole', '{ role: CustomRole | null }', await s.api.get('/custom-roles/mine'))
    await s.auth.signOutOfApi()

    // the Super admin sees the user list, the custom roles and the audit log
    s = await signIn('admin@psi.sample')
    add('users', 'ApiUser[]', await list('users', s.api.get<object[]>('/users')))
    add('customRoles', 'CustomRole[]', await s.api.get('/custom-roles'))
    add('audit', '{ items: AuditEntry[] }', await s.api.get('/audit?take=200'))
    await s.auth.signOutOfApi()

    mkdirSync(OUT_DIR, { recursive: true })
    const { text, starts } = sourceOf(samples)
    writeFileSync(path.join(OUT_DIR, 'samples.ts'), text)
    writeFileSync(
      path.join(OUT_DIR, 'tsconfig.json'),
      JSON.stringify(
        {
          extends: '../../../tsconfig.app.json',
          compilerOptions: { noUnusedLocals: false, tsBuildInfoFile: './tsbuildinfo', paths: { '@/*': ['../../../src/*'] } },
          include: ['samples.ts', '../../../src/vite-env.d.ts'],
          exclude: [],
        },
        null,
        2,
      ),
    )
    const tsc = spawnSync(process.execPath, [path.join(ROOT, 'node_modules/typescript/bin/tsc'), '-p', path.join(OUT_DIR, 'tsconfig.json'), '--noEmit', '--pretty', 'false'], {
      cwd: ROOT,
      encoding: 'utf8',
    })
    // each error, with the compiler's indented explanation lines under it (the last one names the field)
    const errors: string[] = []
    for (const l of `${tsc.stdout}${tsc.stderr}`.split('\n')) {
      if (l.includes('error TS')) {
        const line = Number(/samples\.ts\((\d+),/.exec(l)?.[1] ?? 0)
        const name = [...starts].reverse().find((x) => x.line <= line)?.name ?? '?'
        errors.push(`${name}: ${l.replace(/^.*?error /, '').slice(0, 300)}`)
      } else if (/^\s+\S/.test(l) && errors.length) errors[errors.length - 1] += ` | ${l.trim().slice(0, 300)}`
    }
    // which lists had nothing to check (an empty list proves nothing): seed the database before trusting a pass
    if (empty.length) console.warn(`contract: empty on the server, not checked: ${empty.join(', ')}`)
    expect(errors).toEqual([])
    expect(tsc.status).toBe(0)
  })
})
