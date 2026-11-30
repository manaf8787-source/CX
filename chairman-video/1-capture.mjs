// Step 1 — capture the real Customer Experience Portal screens (React-Frontend) with Playwright.
// Runs the app in its built-in sample-data mode (VITE_API_URL empty), signs in as each demo role
// by writing the app's own sample session, swaps the demo names (lib/demo-seed.mjs) and shows the
// new logo in place of the app's logo — in the captures only. Saves 2x screenshots and the boxes of
// every highlighted element to captures/manifest.json.
//
//   node 1-capture.mjs
import { createRequire } from 'node:module'
import { spawn } from 'node:child_process'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { installDemoSeed } from './lib/demo-seed.mjs'

const HERE = path.dirname(fileURLToPath(import.meta.url))
const APP = path.resolve(HERE, '../React-Frontend')
const require = createRequire(path.join(APP, 'package.json'))
const { chromium } = require('playwright')

const PORT = 5181
const BASE = `http://localhost:${PORT}`
const OUT = path.join(HERE, 'captures'); fs.mkdirSync(OUT, { recursive: true })
const LOGO = 'data:image/png;base64,' + fs.readFileSync(path.join(HERE, 'assets/mark-green-ink.png')).toString('base64')

async function up() { try { return (await fetch(BASE + '/login')).ok } catch { return false } }
let server = null
if (!(await up())) {
  console.log('starting the portal in sample-data mode…')
  server = spawn('npx', ['vite', '--port', String(PORT), '--strictPort'], { cwd: APP, shell: true, stdio: 'ignore', env: { ...process.env, VITE_API_URL: '' } })
  for (let i = 0; i < 80 && !(await up()); i++) await new Promise((r) => setTimeout(r, 500))
}

const USERS = {
  cxmgr: ['u-cxmgr', 'cx.manager@psi.sample'],
  useradmin: ['u-admin2', 'admin2@psi.sample'],
  hrmgr: ['u-hrdir', 'hr.director@psi.sample'],
  envmgmt: ['u-env', 'env.manager@psi.sample'],
  auditmkt: ['u-audit', 'audit@psi.sample'],
}
const browser = await chromium.launch()
const manifest = {}
let page

async function signIn(role) {
  if (page) await page.context().close()
  const ctx = await browser.newContext({ viewport: { width: 1920, height: 1080 }, deviceScaleFactor: 2, locale: 'en-GB', timezoneId: 'Asia/Dubai', reducedMotion: 'reduce' })
  await installDemoSeed(ctx)
  // New logo in the captures only: every app logo becomes the new mark.
  await ctx.addInitScript((logo) => {
    const css = `svg[data-slot="brand-logo"]{visibility:hidden!important}
      .cxv-logo{position:absolute;pointer-events:none;background:url(${logo}) left center/contain no-repeat}`
    const swap = () => {
      if (!document.head) return
      if (!document.getElementById('cxv-css')) { const s = document.createElement('style'); s.id = 'cxv-css'; s.textContent = css; document.head.appendChild(s) }
      document.querySelectorAll('.cxv-logo').forEach((n) => n.remove())
      document.querySelectorAll('svg[data-slot="brand-logo"]').forEach((svg) => {
        const r = svg.getBoundingClientRect(); if (!r.width) return
        const d = document.createElement('div'); d.className = 'cxv-logo'
        const h = r.height * 1.08, w = h * (1217 / 738)
        Object.assign(d.style, { left: r.left + scrollX + 'px', top: r.top + scrollY + (r.height - h) / 2 + 'px', width: w + 'px', height: h + 'px', zIndex: 2147483647 })
        document.body.appendChild(d)
      })
    }
    window.__cxvSwap = swap
    // Phone numbers the app builds at runtime (not in the source): mask them in the page text.
    const mask = (root) => {
      const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
      for (let n = w.nextNode(); n; n = w.nextNode()) {
        const v = n.nodeValue
        if (/\+971/.test(v)) n.nodeValue = v.replace(/\+971[\s-]?5\d[\d\s-]{6,10}\d/g, '+000 00 000 0000')
      }
    }
    window.__cxvMask = () => mask(document.body)
  }, LOGO)
  page = await ctx.newPage()
  page.on('pageerror', (e) => console.warn('  page error:', e.message.slice(0, 160)))
  await page.goto(BASE + '/login')
  const [uid, email] = USERS[role]
  await page.evaluate(([uid, email, role]) => {
    localStorage.clear()
    localStorage.setItem('psicx.session', JSON.stringify({ userId: uid, email, displayName: null, signedInAt: new Date().toISOString() }))
    localStorage.setItem('psicx.role', role)
    const done = {}; for (const r of ['cxmgr', 'cxteam', 'envmgmt', 'hrmgr', 'useradmin', 'admin', 'marketing', 'auditmkt']) done[r] = true
    localStorage.setItem('psicx.tour', JSON.stringify({ done }))
    localStorage.setItem('psicx.lang', 'en'); localStorage.setItem('psicx.theme', 'light'); localStorage.setItem('psicx.home.startHere', 'closed')
  }, [uid, email, role])
  await page.goto(BASE + '/home'); await page.waitForLoadState('networkidle', { timeout: 60000 }).catch(() => {}); await page.waitForTimeout(1500)
}

async function go(p) {
  await page.evaluate((p) => { history.pushState({}, '', p); dispatchEvent(new PopStateEvent('popstate')) }, p)
  await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {}); await page.waitForTimeout(1600)
  const at = new URL(page.url()).pathname
  if (at !== p) console.warn(`  ! ${p} landed on ${at}`)
}

async function boxOf(sel) {
  if (sel.startsWith('card:')) {
    const b = await page.evaluate((t) => {
      const els = [...document.querySelectorAll('main h1, main h2, main h3, main h4, main p, main div, main span')]
        .filter((e) => e.children.length === 0 && e.textContent.includes(t))
      for (const e of els) {
        for (let a = e.parentElement; a && a !== document.body; a = a.parentElement) {
          const r = a.getBoundingClientRect()
          if (/surface-|rounded-(2xl|3xl|xl)/.test(String(a.className)) && r.height > 60) return { x: r.left + scrollX, y: r.top + scrollY, w: r.width, h: r.height }
        }
      }
      return null
    }, sel.slice(5))
    if (!b) console.warn('  (skip, no card:', sel + ')')
    return b
  }
  const loc = page.locator(sel).first()
  if (!(await loc.count())) { console.warn('  (skip, not on screen:', sel + ')'); return null }
  const b = await loc.boundingBox(); if (!b) { console.warn('  (skip, hidden:', sel + ')'); return null }
  const s = await page.evaluate(() => ({ x: scrollX, y: scrollY }))
  return { x: b.x + s.x, y: b.y + s.y, w: b.width, h: b.height }
}
function union(bs) {
  const x = Math.min(...bs.map((b) => b.x)), y = Math.min(...bs.map((b) => b.y))
  return { x, y, w: Math.max(...bs.map((b) => b.x + b.w)) - x, h: Math.max(...bs.map((b) => b.y + b.h)) - y }
}
async function shot(name, elements) {
  await page.evaluate(() => { scrollTo(0, 0); document.activeElement?.blur?.() })
  await page.mouse.move(0, 0)
  await page.evaluate(() => document.fonts.ready)
  await page.waitForTimeout(400)
  await page.evaluate(() => { window.__cxvMask && window.__cxvMask(); window.__cxvSwap && window.__cxvSwap() })
  const boxes = {}
  for (const [k, sel] of Object.entries(elements)) {
    const list = (await Promise.all((Array.isArray(sel) ? sel : [sel]).map(boxOf))).filter(Boolean)
    if (list.length) boxes[k] = union(list)
  }
  const file = `${name}.png`
  await page.screenshot({ path: path.join(OUT, file), fullPage: true, caret: 'hide', animations: 'disabled' })
  const size = await page.evaluate(() => ({ w: document.documentElement.scrollWidth, h: document.documentElement.scrollHeight }))
  manifest[name] = { file, w: size.w, h: size.h, boxes }
  console.log('✓', name, `${size.w}x${size.h}`, Object.keys(boxes).length + '/' + Object.keys(elements).length, 'boxes')
}
const tab = async (label) => { await page.click(`[role=tab]:has-text("${label}")`); await page.waitForTimeout(1000) }
const card = (text) => `card:${text}`

// --- Admin (the Chairman's blue role): survey contact rules and integrations ---------------
await signIn('useradmin')
await go('/admin/contact-rules')
await shot('contact', {
  title: 'h1',
  global: card('Global cap per person'),
  invitesRow: [':text("Invitations at most")', 'main input >> nth=1'],
  gap: [':text("Minimum gap")', 'main input >> nth=2'],
  perProduct: card('Per product'),
  products: [':text("PSI Real Estate (sales and leasing)")', ':text("PSI Wallet")', 'main input >> nth=-1'],
})
await go('/admin/integrations')
await shot('integrations', {
  title: 'h1',
  grid: 'div.grid:has(:text("PSI CRM · Abu Dhabi"))',
  crmAuh: 'div:has(> div :text-is("PSI CRM · Abu Dhabi")) >> nth=-1',
  crms: [':text-is("PSI CRM · Abu Dhabi")', ':text-is("PSI CRM · Dubai")', ':text-is("PSI CRM · PSI Assets")'],
  whatsapp: ':text("WhatsApp Business")',
  app: ':text("PSI Real Estate app and PSI Website")',
  facebook: ':text-is("Facebook Pages")',
  instagram: ':text-is("Instagram")',
})

// --- Customer Experience manager ---------------------------------------------------------------
await signIn('cxmgr')
await go('/customers')
await shot('customers', {
  title: 'h1',
  table: 'table',
  typeCol: 'th:has-text("Type")',
  sourceCol: 'th:has-text("Source")',
  firstRow: 'tbody tr >> nth=0',
  rows: ['tbody tr >> nth=0', 'tbody tr >> nth=7'],
})
await page.click('tbody tr >> nth=0'); await page.waitForTimeout(1800)
await shot('person', {
  title: 'h1',
  profile: card('Profile'),
  stitched: [':text("Identity stitched by")', ':text("crm-")'],
  counts: [':text-is("Interactions")', ':text-is("Days since last contact")'],
  steps: [':text-is("1 Listen")', ':text-is("6 Report")'],
})
await go('/settings/public-mentions')
await shot('mentions', {
  title: 'h2:has-text("Public mentions"), h1',
  kpis: 'div.grid:has(:text("Mentions"))',
  platforms: ':text("All platforms")',
  facebook: 'button:has-text("Facebook"), :text-matches("^Facebook \\\\d+")',
  instagram: 'button:has-text("Instagram"), :text-matches("^Instagram \\\\d+")',
  late: ':text("Over 48 h, no reply")',
})
await go('/actions/corrective')
await shot('fixes', { title: 'h1', steps: 'nav[aria-label*="step" i], ol', cards: ':text("CA-212")', effective: ':text-is("Effective")' })
await page.locator(':text("CA-212")').first().click(); await page.waitForTimeout(1500)
await shot('fix_detail', {
  dialog: '[role=dialog]',
  stepper: '[role=dialog] :text("5 Check")',
  problem: '[role=dialog] :text("The problem")',
  worked: '[role=dialog] :text("How we know it worked")',
  owner: '[role=dialog] :text("Owner:")',
  decide: '[role=dialog] button:has-text("Decide")',
})
await page.keyboard.press('Escape'); await page.waitForTimeout(600)
await go('/settings/ai-team')
await shot('aiteam', { title: 'h2:has-text("The AI team")', path: ':text("The path every event walks")', verify: ':text-is("Verification")', agents: ':text("Ten single-task agents")' })
await go('/personas')
await shot('personas', { title: 'h1', how: ':text("How personas are built")', ranked: ':text("Ranked next campaigns")', table: 'table' })
await go('/actions/investigations')
await shot('investigations', {
  title: 'h1',
  thin: ':text("Thin-evidence patterns awaiting a request")',
  thinCard: card('Thin-evidence patterns'),
  row1: [':text("Promise not kept — PSI Assets team")', 'main button:has-text("Request") >> nth=0'],
  request1: 'main button:has-text("Request") >> nth=0',
  select1: 'main [role=combobox]:has-text("Customer interviews") >> nth=0',
  inv2: [':text-is("INV-2")', 'main button:has-text("Record the result") >> nth=1'],
})
await page.locator('main [role=combobox]:has-text("Customer interviews")').first().click(); await page.waitForTimeout(400)
await page.locator('[role=option]:has-text("Mystery shopper check")').click(); await page.waitForTimeout(400)
await shot('investigations_ms', { select1: 'main [role=combobox] >> nth=0', request1: 'main button:has-text("Request") >> nth=0', row1: [':text("Promise not kept — PSI Assets team")', 'main button:has-text("Request") >> nth=0'], thinCard: card('Thin-evidence patterns') })
await go('/settings/mystery-shopper')
await shot('shopper', { title: 'h2:has-text("Mystery shopper")', tiles: 'div.grid:has(:text("Average score"))', table: 'table', opened: ':text("case opened")' })

// --- Internal Audit and Marketing Lead: campaign audit --------------------------------------------
await signIn('auditmkt')
await go('/settings/campaign-audit')
await shot('campaigns', {
  title: 'h2:has-text("Marketing campaigns")',
  kpis: 'div.grid:has(:text("Leads they brought"))',
  leads: ':text("Leads they brought")',
  nobody: ':text("Nobody contacted yet")',
  tabs: '[role=tablist]',
  auditTab: '[role=tab]:has-text("Audit after the run")',
})
await tab('Audit after the run')
await shot('campaigns_audit', { tabs: '[role=tablist]', main: '[role=tabpanel][data-state=active]' })

// --- Environment CEO (Dubai) ------------------------------------------------------------------------
await signIn('envmgmt')
await shot('ceo', { env: 'header :text("Dubai"), :text-is("Dubai") >> nth=0', brief: ':text("Your day in")', tiles: 'div.grid:has(:text("NPS"))' })

// --- HR director --------------------------------------------------------------------------------------
await signIn('hrmgr')
await go('/settings/hr-team')
await shot('hr', { title: 'h1', brief: 'div.grid:has(:text("HR callbacks waiting"))', tabs: '[role=tablist]' })
await tab('Employee personas')
await shot('hr_personas', { tab: '[role=tab]:has-text("Employee personas")', panel: '[role=tabpanel][data-state=active]', star: ':text("Star performer")', support: ':text("Needs support")' })
await tab('Employee surveys')
await shot('hr_surveys', { tab: '[role=tab]:has-text("Employee surveys")', panel: '[role=tabpanel][data-state=active]', list: ':text-is("Employee surveys")', kpis: 'div.grid:has(:text("Live surveys"))', newBtn: 'button:has-text("New survey")' })

fs.writeFileSync(path.join(OUT, 'manifest.json'), JSON.stringify(manifest, null, 1))
console.log('manifest written:', Object.keys(manifest).length, 'shots')
await browser.close()
if (server) server.kill()
