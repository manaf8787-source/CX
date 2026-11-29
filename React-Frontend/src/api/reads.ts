import type { CorrectiveAction, EnvScope, Investigation, Pattern, Signal } from '../types'
import { api, envQuery } from './client'

// The read calls the portal already makes, answered by the backend instead of the sample data.
// Same names and same shapes as the types in src/types, so the screens do not change.

export const listSignals = (env: EnvScope) => api.get<Signal[]>(`/signals${envQuery(env)}`)
export const listPatterns = (env: EnvScope) => api.get<Pattern[]>(`/patterns${envQuery(env)}`)
export const listFixes = (env: EnvScope) => api.get<CorrectiveAction[]>(`/fixes${envQuery(env)}`)
export const listInvestigations = () => api.get<Investigation[]>('/investigations')
