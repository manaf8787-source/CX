import { createRequire } from 'node:module'
const require = createRequire('C:/Users/xele/Desktop/CX/React-Frontend/package.json')
const { chromium } = require('playwright')
const BASE = 'http://localhost:5181'
const b = await chromium.launch()
async function as(role, uid, email) {
  const ctx = await b.newContext({ viewport: { width: 1600, height: 900 } }); const p = await ctx.newPage()
  await p.goto(BASE + '/login')
  await p.evaluate(([uid, email, role]) => {
    localStorage.setItem('psicx.session', JSON.stringify({ userId: uid, email, displayName: null, signedInAt: new Date().toISOString() }))
    localStorage.setItem('psicx.role', role)
    const d = {}; for (const r of ['cxmgr','cxteam','envmgmt','hrmgr','useradmin','admin','marketing','auditmkt']) d[r] = true
    localStorage.setItem('psicx.tour', JSON.stringify({ done: d })); localStorage.setItem('psicx.lang','en'); localStorage.setItem('psicx.theme','light')
  }, [uid, email, role])
  await p.goto(BASE + '/home'); await p.waitForTimeout(1500)
  return p
}
const nav = async (p, path) => { await p.evaluate((path) => { history.pushState({}, '', path); dispatchEvent(new PopStateEvent('popstate')) }, path); await p.waitForTimeout(1500); console.log(path, '->', new URL(p.url()).pathname) }
const snap = (p, n) => p.screenshot({ path: n + '.png', fullPage: true })

let p = await as('auditmkt', 'u-audit', 'audit@psi.sample'); await nav(p, '/settings/campaign-audit'); await snap(p, 'b_campaign')
p = await as('hrmgr', 'u-hrdir', 'hr.director@psi.sample'); await nav(p, '/settings/hr-team')
for (const tab of ['Employee personas', 'Employee surveys']) { await p.click(`[role=tab]:has-text("${tab}")`).catch(() => console.log('no tab', tab)); await p.waitForTimeout(900); await snap(p, 'b_hr_' + tab.split(' ')[1]) }
p = await as('cxmgr', 'u-cxmgr', 'cx.manager@psi.sample')
await nav(p, '/customers'); await snap(p, 'b_customers')
await nav(p, '/settings/ai-team'); await snap(p, 'b_aiteam')
await nav(p, '/actions/corrective'); await p.locator('text=CA-212').first().click().catch(() => console.log('no CA')); await p.waitForTimeout(1200); await snap(p, 'b_ca_detail')
await b.close()
