// 29 Nov: every endpoint a screen calls exists on the server. The backend keeps its list of endpoints in contract/routes.txt (written
// and checked by its ApiContractTests); this test reads every `api.get/post/put/del(...)` in the portal and fails on one that is not in
// that list. Skipped when the backend folder is not next to this one (the list is not found).
import { existsSync, readFileSync, readdirSync, statSync } from 'node:fs'
import path from 'node:path'
import { describe, expect, it } from 'vitest'

const ROOT = path.resolve(import.meta.dirname, '../..')
const CANDIDATES = ['../Backend/PsiCx/contract/routes.txt', '../Backend/contract/routes.txt']
const routesFile = CANDIDATES.map((p) => path.resolve(ROOT, p)).find((p) => existsSync(p))

export interface Call {
  method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'
  path: string
  file: string
}

/** Stands for one ${...} while a path is read. */
const HOLE = '«param»'

const VERB = { get: 'GET', post: 'POST', put: 'PUT', patch: 'PATCH', del: 'DELETE' } as const

/** Every `api.<verb>(<literal path>` in one file. A path that is not a literal is reported with path '?'. */
export function callsIn(source: string, file: string): Call[] {
  const out: Call[] = []
  const re = /\bapi\s*\.\s*(get|post|put|patch|del)\b/g
  for (let m = re.exec(source); m; m = re.exec(source)) {
    let i = m.index + m[0].length
    const skipSpace = () => {
      while (/\s/.test(source[i] ?? '')) i++
    }
    skipSpace()
    if (source[i] === '<') {
      // the type argument: skip to its closing >, minding nested <...> (and ignoring the > of =>)
      let depth = 0
      for (; i < source.length; i++) {
        const c = source[i]
        if (c === '<') depth++
        else if (c === '>' && source[i - 1] !== '=') {
          depth--
          if (depth === 0) {
            i++
            break
          }
        }
      }
      skipSpace()
    }
    if (source[i] !== '(') continue // e.g. `api.get` passed as a value
    i++
    skipSpace()
    const q = source[i]
    if (q !== "'" && q !== '"' && q !== '`') {
      out.push({ method: VERB[m[1] as keyof typeof VERB], path: '?', file })
      continue
    }
    let j = i + 1
    let text = ''
    while (j < source.length && source[j] !== q) {
      if (q === '`' && source[j] === '$' && source[j + 1] === '{') {
        let depth = 0
        let k = j + 1
        for (; k < source.length; k++) {
          if (source[k] === '{') depth++
          else if (source[k] === '}' && --depth === 0) break
        }
        text += HOLE // one placeholder per ${...}
        j = k + 1
        continue
      }
      text += source[j++]
    }
    out.push({ method: VERB[m[1] as keyof typeof VERB], path: normalize(text), file })
  }
  return out
}

/** `/fixes/${id}/start` → `/api/v1/fixes/{}/start`; `/signals${envQuery(env)}` → `/api/v1/signals`; the query string goes. */
export function normalize(raw: string): string {
  const parts = raw.split('/').map((seg) => (seg === HOLE ? '{}' : seg.split(HOLE)[0]))
  const p = parts.join('/').replace(/\?.*$/, '')
  return `/api/v1${p}`.replace(/\/$/, '')
}

/** A call matches a route when every segment is equal or either side has {} there. */
export function matches(call: Call, route: string): boolean {
  const [method, routePath] = route.split(' ')
  if (method !== call.method) return false
  const a = call.path.split('/')
  const b = routePath.split('/')
  return a.length === b.length && a.every((s, k) => s === b[k] || s === '{}' || b[k] === '{}')
}

function sourceFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = path.join(dir, name)
    if (statSync(full).isDirectory()) return sourceFiles(full)
    return /\.(ts|tsx)$/.test(name) && !/\.test\.(ts|tsx)$/.test(name) && !full.includes(`${path.sep}test${path.sep}`) ? [full] : []
  })
}

describe('reading the calls', () => {
  it('finds literal, templated and typed calls', () => {
    const src = [
      "api.get<Signal[]>('/signals')",
      'api.post<{ fix: CorrectiveAction; investigation: Investigation | null }>(`/fixes/${id(fixId)}/investigate-first`, {})',
      'api.get<import(\'../types\').X[]>(`/signals${envQuery(env)}`)',
      "api\n  .get<{ unread: number }>('/notifications')",
      'api.post(`/users/${encodeURIComponent(id)}/${status === \'x\' ? \'deactivate\' : \'reactivate\'}`, {})',
      'api.post<ServerChecklist>(`/ms/checklists?id=${enc(c.id)}`, b)',
      'api.del(path)',
    ].join('\n')
    expect(callsIn(src, 'x.ts').map((c) => `${c.method} ${c.path}`)).toEqual([
      'GET /api/v1/signals',
      'POST /api/v1/fixes/{}/investigate-first',
      'GET /api/v1/signals',
      'GET /api/v1/notifications',
      'POST /api/v1/users/{}/{}',
      'POST /api/v1/ms/checklists',
      'DELETE ?',
    ])
  })

  it('matches parameters on either side', () => {
    const call: Call = { method: 'POST', path: '/api/v1/users/{}/{}', file: '' }
    expect(matches(call, 'POST /api/v1/users/{}/deactivate')).toBe(true)
    expect(matches(call, 'GET /api/v1/users/{}/deactivate')).toBe(false)
    expect(matches({ ...call, path: '/api/v1/settings/gift_settings', method: 'GET' }, 'GET /api/v1/settings/{}')).toBe(true)
  })
})

describe.skipIf(!routesFile)('the portal and the API agree on the endpoints', () => {
  const routes = routesFile
    ? readFileSync(routesFile, 'utf8')
        .split(/\r?\n/)
        .filter((l) => l && !l.startsWith('#'))
    : []
  const calls = sourceFiles(path.join(ROOT, 'src')).flatMap((f) => callsIn(readFileSync(f, 'utf8'), path.relative(ROOT, f)))

  it('finds the calls', () => {
    expect(calls.length).toBeGreaterThan(80)
  })

  it('every call names its endpoint as text (so it can be checked)', () => {
    expect(calls.filter((c) => c.path === '?').map((c) => `${c.file}: ${c.method}`)).toEqual([])
  })

  it('every endpoint a screen calls exists on the server', () => {
    const missing = calls.filter((c) => c.path !== '?' && !routes.some((r) => matches(c, r))).map((c) => `${c.method} ${c.path}  (${c.file})`)
    expect(missing).toEqual([])
  })
})
