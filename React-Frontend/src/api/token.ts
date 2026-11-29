const KEY = 'psicx.token'
let memory: string | null = null

/** The session token the backend gave at sign-in. Kept in sessionStorage so closing the browser signs the person out (and in memory when storage is blocked). */
export function getToken(): string | null {
  try {
    return sessionStorage.getItem(KEY) ?? memory
  } catch {
    return memory
  }
}

export function setToken(token: string | null) {
  memory = token
  try {
    if (token) sessionStorage.setItem(KEY, token)
    else sessionStorage.removeItem(KEY)
  } catch {
    /* storage can be blocked; the token stays in memory for this page */
  }
}
