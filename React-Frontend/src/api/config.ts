/**
 * Where the backend lives. Set VITE_API_URL (for example http://localhost:5080) in .env.local to talk to the real API.
 * Left empty, the portal keeps running on its sample data exactly as before, so nothing breaks for people without the backend.
 */
// Unit tests (vitest, mode "test") always run on the sample data, even when .env.local points at a backend.
// The tests that talk to a real backend run with --mode apitest (see src/api/README.md).
const raw = import.meta.env.MODE === 'test' ? '' : ((import.meta.env.VITE_API_URL as string | undefined) ?? '')

export const API_URL = raw.replace(/\/+$/, '')
export const apiEnabled = API_URL.length > 0
