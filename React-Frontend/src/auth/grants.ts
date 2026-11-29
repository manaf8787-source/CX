/**
 * Per-person page grants (29 Nov, owner): pages given to or taken from one person, on top of their role's pages. Mystery shopper is the
 * first: on for the CX side by default, and the CX manager can give it to anyone or take it from a CX team member. The users store
 * registers the provider (it knows who is signed in); the access rules read it. Kept apart so the access rules do not import the store.
 */
export interface PersonGrants {
  allow: string[]
  deny: string[]
}
let provider: () => PersonGrants = () => ({ allow: [], deny: [] })
export function setPersonGrants(fn: () => PersonGrants) {
  provider = fn
}
export function personGrants(): PersonGrants {
  return provider()
}
