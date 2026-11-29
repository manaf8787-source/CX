/**
 * Where the backend lives. Set VITE_API_URL (for example http://localhost:5080) in .env.local to talk to the real API.
 * Left empty, the portal keeps running on its sample data exactly as before, so nothing breaks for people without the backend.
 */
const raw = (import.meta.env.VITE_API_URL as string | undefined) ?? ''

export const API_URL = raw.replace(/\/+$/, '')
export const apiEnabled = API_URL.length > 0
