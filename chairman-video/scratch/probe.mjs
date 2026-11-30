import { createRequire } from 'node:module'
const require = createRequire('C:/Users/xele/Desktop/CX/React-Frontend/package.json')
const { chromium } = require('playwright')
const BASE = 'http://localhost:5181'
const b = await chromium.launch(); const p = await (await b.newContext({ viewport: { width: 1600, height: 900 } })).newPage()
p.on('console', m => { if (m.type()==='error') console.log('ERR', m.text().slice(0,200)) })
await p.goto(BASE + '/login')
await p.evaluate(() => { localStorage.setItem('psicx.session', JSON.stringify({ userId:'u-cxmgr', email:'cx.manager@psi.sample', displayName:null, signedInAt:new Date().toISOString() })); localStorage.setItem('psicx.role','cxmgr'); localStorage.setItem('psicx.tour', JSON.stringify({cxmgr:true})) })
await p.goto(BASE + '/actions/corrective'); console.log('a', p.url()); await p.waitForTimeout(1500); console.log('b', p.url())
await p.click('a:has-text("Problems and fixes")').catch(e=>console.log('noclick')); await p.waitForTimeout(1500); console.log('c', p.url())
console.log(await p.evaluate(() => [...document.querySelectorAll('nav a')].map(a => a.getAttribute('href')).join(' ')))
await b.close()
