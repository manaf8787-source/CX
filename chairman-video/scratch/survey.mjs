import { createRequire } from 'node:module'
const require = createRequire('C:/Users/xele/Desktop/CX/React-Frontend/package.json')
const { chromium } = require('playwright')
const BASE = 'http://localhost:5181'
const users = { cxmgr: ['u-cxmgr','cx.manager@psi.sample'], useradmin: ['u-admin2','admin2@psi.sample'], hrmgr: ['u-hrdir','hr.director@psi.sample'], envmgmt: ['u-env','env.manager@psi.sample'] }
const plan = {
  cxmgr: ['/home','/inbox','/customers','/personas','/actions/corrective','/actions/signals','/actions/investigations','/actions/shopper-cases','/actions/ai-insights','/settings/surveys','/settings/campaign-audit','/settings/public-mentions','/settings/crm-mapping','/settings/maintenance','/settings/mystery-shopper','/settings/ai-team','/settings/escalation-matrix','/settings/rules','/overview','/close-the-loop'],
  useradmin: ['/admin/users','/admin/contact-rules','/admin/integrations','/settings/feeds','/home','/settings/hr-team'],
  hrmgr: ['/home','/settings/hr-team'],
  envmgmt: ['/home','/actions/corrective'],
}
const b = await chromium.launch()
for (const [role, paths] of Object.entries(plan)) {
  const ctx = await b.newContext({ viewport: { width: 1600, height: 900 } })
  const p = await ctx.newPage()
  await p.goto(BASE + '/login')
  const [uid, email] = users[role]
  await p.evaluate(([uid, email, role]) => {
    localStorage.setItem('psicx.session', JSON.stringify({ userId: uid, email, displayName: null, signedInAt: new Date().toISOString() }))
    localStorage.setItem('psicx.role', role)
    const all = {}; for (const r of ['cxmgr','cxteam','envmgmt','hrmgr','useradmin','admin','marketing','auditmkt']) all[r] = true
    localStorage.setItem('psicx.tour', JSON.stringify(all)); localStorage.setItem('psicx.lang','en'); localStorage.setItem('psicx.theme','light')
  }, [uid, email, role])
  for (const path of paths) {
    if (!p.url().startsWith(BASE + '/') || p.url().endsWith('/login')) { await p.goto(BASE + '/home'); await p.waitForTimeout(1500) }
    await p.evaluate((path) => { history.pushState({}, '', path); dispatchEvent(new PopStateEvent('popstate')) }, path)
    await p.waitForLoadState('networkidle'); await p.waitForTimeout(1500)
    const url = new URL(p.url()).pathname
    await p.screenshot({ path: `${role}${path.replaceAll('/','_')}.png`, fullPage: true })
    const h = await p.evaluate(() => document.documentElement.scrollHeight)
    console.log(role, path, url === path ? 'ok' : '-> ' + url, h)
  }
  await ctx.close()
}
await b.close()
