import { API_URL } from './config'
import { getToken, setToken } from './token'

/** A refused or failed call. status 401 = not signed in, 403 = not allowed, 404 = not found, 409 = someone changed it first, 400 = bad input. */
export class ApiError extends Error {
  status: number
  problems: string[]
  constructor(status: number, message: string, problems: string[] = []) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.problems = problems
  }
}

/** Fired when the backend says the session is over, so the app can send the person to the sign-in page. */
export const UNAUTHORIZED_EVENT = 'psicx:unauthorized'

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  const token = getToken()
  if (token) headers.Authorization = `Bearer ${token}`
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  const res = await fetch(`${API_URL}/api/v1${path}`, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) })
  if (res.status === 204) return undefined as T
  const text = await res.text()
  const data: unknown = text ? JSON.parse(text) : undefined
  if (!res.ok) {
    const problem = (data ?? {}) as { title?: string; problems?: string[] }
    if (res.status === 401 && token) {
      setToken(null)
      if (typeof window !== 'undefined') window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
    }
    throw new ApiError(res.status, problem.title ?? `Request failed (${res.status})`, problem.problems)
  }
  return data as T
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body ?? {}),
  put: <T>(path: string, body: unknown) => request<T>('PUT', path, body),
  patch: <T>(path: string, body: unknown) => request<T>('PATCH', path, body),
  del: <T = void>(path: string) => request<T>('DELETE', path),
}

/** "?env=auh" for one environment, nothing for "all". */
export function envQuery(env: string): string {
  return env === 'all' ? '' : `?env=${encodeURIComponent(env)}`
}
