import type { CorrectiveAction, EnvScope, Investigation, Pattern, Signal } from '../types'
import { api, envQuery } from './client'
import { stripNulls } from './fixes'

// The read calls the portal already makes, answered by the backend instead of the sample data.
// Same names and same shapes as the types in src/types, so the screens do not change. The server writes an empty field as null;
// the types say "absent" (`agentRef?: string`), so the nulls are dropped here (29 Nov, found by the API contract test).

const clean = <T,>(list: T[]) => list.map(stripNulls)

export const listSignals = (env: EnvScope) => api.get<Signal[]>(`/signals${envQuery(env)}`).then(clean)
export const listPatterns = (env: EnvScope) => api.get<Pattern[]>(`/patterns${envQuery(env)}`).then(clean)
export const listFixes = (env: EnvScope) => api.get<CorrectiveAction[]>(`/fixes${envQuery(env)}`).then(clean)
export const listInvestigations = () => api.get<Investigation[]>('/investigations').then(clean)
