import { apiEnabled } from './config'
import { boot, collectionOfStore, saveCollection } from './collections'

/**
 * The small shared stores (gift register, reply library, product routing...) used to live in each browser's localStorage, so every
 * person saw their own copy. With the backend on, the same calls read and write the database instead, and everyone sees one copy.
 * Keys that belong to one browser only (language, theme, sidebar, tour, session) stay in localStorage.
 */
export const SHARED_KEYS = new Set([
  // 'psicx.customRoles': 29 Nov, on the server's /custom-roles (data/customRoles.ts)
  // 'psicx.gifts': 29 Nov, on the server's /gifts (data/gifts.ts)
  'psicx.maintEvaluations',
  'psicx.marketingAudit',
  'psicx.surveySets',
  'psicx.surveyCampaigns',
  'psicx.surveyCampaignsSeeded',
  // 'psicx.callAssignments': 30 Nov, a field of each row on the server's /close-the-loop (data/callAssignments.ts)
  'psicx.away', // 30 Nov: the setting cx_away (the server gives no new rows to someone on leave)
  'psicx.agentSettings',
  'psicx.noticeRecipients', // 30 Nov: the setting notice_recipients
  'psicx.productRouting', // 30 Nov: the setting product_routing
  'psicx.replyLibrary',
  'psicx.shopperWorkflow', // 30 Nov: the setting shopper_workflow
  'psicx.shopperCases',
  'psicx.integrations', // 30 Nov: the setting integrations
  // 'psicx.hrSlaRules': 30 Nov, on the server's /hr/sla/rules (data/hrSla.ts)
  'psicx.hrStageMap',
  'psicx.brightcallMapping',
  'psicx.callSurveyRule',
  'psicx.campaignLinks',
  'psicx.msBranches', // 30 Nov: the setting ms_branches (where a mystery shopper visit happens)
  // 'psicx.msBuilder': 29 Nov, on the server's /ms/checklists and /ms/scenarios (data/msBuilder.ts)
])

const shared = (key: string) => apiEnabled && SHARED_KEYS.has(key)

/** Heads and C-level are informed only and external shoppers keep nothing here: their browser never saves a store. */
const readOnly = () => boot.me?.roleId === 'exec' || boot.me?.roleId === 'shopper'

/** Same three calls as localStorage, so a store changes one word to move to the database. */
export const sharedStorage = {
  getItem(key: string): string | null {
    if (!shared(key)) return localStorage.getItem(key)
    const doc = boot.docs.get(collectionOfStore(key))
    return doc ? JSON.stringify(doc.value) : null
  },
  setItem(key: string, value: string): void {
    if (!shared(key)) return localStorage.setItem(key, value)
    if (!boot.signedIn || readOnly()) return
    const name = collectionOfStore(key)
    // a store that writes what is already saved (a default written when the page loads) sends nothing
    if (boot.docs.has(name) && JSON.stringify(boot.docs.get(name)!.value) === value) return
    void saveCollection(name, JSON.parse(value))
  },
  removeItem(key: string): void {
    if (!shared(key)) return localStorage.removeItem(key)
    if (!boot.signedIn || readOnly()) return
    void saveCollection(collectionOfStore(key), null)
  },
}
