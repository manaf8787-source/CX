// Demo seed for the React portal: swaps every realistic surname, first-name-only staff name
// and phone number in the sample data for clearly invented ones, at capture time only.
// The app's source is not touched: Playwright rewrites the modules Vite serves from /src/.
// Rule: common first name + made-up family name (e.g. "Sara Belcarro").

const SURNAMES = {
  Haddad: 'Belcarro', Khoury: 'Quillfeather', Saleh: 'Zentrovik', Nasser: 'Pindlewick', Qasim: 'Crumbleton',
  Hamad: 'Velloquay', Farouk: 'Pellwhistle', Aziz: 'Dorflax', Mansour: 'Trumbleby', Hamdan: 'Fennimoot',
  Qasem: 'Quorvell', Barakat: 'Sprocketti', Darwish: 'Yellowquist', Shami: 'Kazoodle', Rahman: 'Rumbellow',
  Fares: 'Snorvig', Menon: 'Tumblewick', Fernandes: 'Aldervane', Smith: 'Marblethorn', Petrova: 'Wobblethorpe',
  Odeh: 'Quincefield', Khalil: 'Kazimbo', Saad: 'Sprindle', Nimer: 'Rubbleton', Hashimi: 'Tinklevar',
  Zuabi: 'Hobbleford', Younes: 'Nibbleworth', Taha: 'Brambleton', Salem: 'Fizzlewick', Sabbagh: 'Gorvanti',
  Nasr: 'Mellowquist', Mousa: 'Quibbleton', Mansoori: 'Druvanne', Jaber: 'Teaglepot', Idris: 'Wimbleshaw',
  Halabi: 'Corvallin', Ghanem: 'Plumtrevor', Fouad: 'Vantelbury', Adel: 'Snickerfield', Samir: 'Trindlewood',
}

// Staff stored with a first name only (data/users.ts, gifts, mentions…), as quoted strings
const USERS = {
  "'Abeer'": "'Abeer Quillbrooke'",
  "'Muhannad'": "'Hani Velvetrow'",
  "'Dina'": "'Dina Copperwhistle'",
  "'Firas'": "'Firas Lanternby'",
  "'Niveen'": "'Niveen Thistlewaite'",
}
// Abbreviated names like 'Lina K.' (mystery shoppers, agents): initial → invented surname
const INITIAL = { A: 'Applequirk', B: 'Bramblewick', D: 'Dunderfold', H: 'Hazelwhim', K: 'Kettlesnap', L: 'Lumbertoe',
  M: 'Moonwhistle', N: 'Nettlecomb', P: 'Pebbleworth', R: 'Rumblequist', S: 'Snaffleby', T: 'Tumbledown' }

export function seed(js) {
  let out = js
  for (const [real, fake] of Object.entries(USERS)) {
    out = out.split(real).join(fake)
    out = out.split(real.replaceAll("'", '"')).join(fake.replaceAll("'", '"'))
  }
  out = out.replace(/(['"`])([A-Z][a-z]+) ([A-Z])\.\1/g, (m, q, first, i) => (INITIAL[i] ? `${q}${first} ${INITIAL[i]}${q}` : m))
  out = out.replace(/\bAl Mansoori\b/g, 'Druvanne')
  for (const [real, fake] of Object.entries(SURNAMES)) out = out.replace(new RegExp(`\\b${real}\\b`, 'g'), fake)
  // UAE mobile numbers → obviously fake
  out = out.replace(/\+971[ -]?5\d[ -]?\d{3}[ -]?\d{4}/g, '+000 00 000 0000')
  out = out.replace(/[a-z]+\.[a-z]@[a-z]+\.example/g, 'demo.shopper@example.invalid')
  out = out.replace(/\+9715\d{8}/g, '+000 00 000 0000')
  return out
}

/** Install on a Playwright context. Only the app's own source modules are rewritten. */
export async function installDemoSeed(ctx) {
  await ctx.route(/\/src\/(data|services|pages|components|lib|auth)\/.*\.tsx?(\?.*)?$/, async (route) => {
    const res = await route.fetch()
    await route.fulfill({ response: res, body: seed(await res.text()) })
  })
}
