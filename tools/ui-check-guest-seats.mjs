// Headless-Chromium check of the roster note for seats kept for make-up guests, against a running
// Development app (demo seed, fresh database). Usage as tools/ui-check.mjs:
//        BASE=http://localhost:5080 OUT=docs node tools/ui-check-guest-seats.mjs
// The seed books Owen's make-up into the coming session of "Form 4 Add Maths (weekend)".
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const browser = await chromium.launch();
const page = await newSignedInPage(browser, base, { viewport: { width: 1280, height: 900 }, deviceScaleFactor: 1 });
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
page.on('pageerror', e => errors.push(String(e)));
const text = async sel => (await page.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();

const classes = await (await page.request.get(`${base}/api/classes`)).json();
const weekend = classes.find(c => c.name === 'Form 4 Add Maths (weekend)');
const roster = await (await page.request.get(`${base}/api/classes/${weekend.id}/roster`)).json();
console.log('api:', JSON.stringify({ capacity: roster.capacity, seatsHeld: roster.seatsHeld, seatsFree: roster.seatsFree, makeUpGuestSeats: roster.makeUpGuestSeats }));
if (roster.makeUpGuestSeats < 1 || roster.seatsFree !== roster.capacity - roster.seatsHeld - roster.makeUpGuestSeats) {
  throw new Error('seed guest not counted');
}

await page.goto(`${base}/classes/${weekend.id}/roster`);
await page.waitForFunction(() => window.Blazor !== undefined);
await page.waitForTimeout(1500);
console.log('seats:', await text('.seatsum'));
console.log('note:', await text('.guestnote'));
await page.locator('header, .seatsum').first().scrollIntoViewIfNeeded();
await page.screenshot({ path: `${out}/roster-guest.png`, clip: { x: 0, y: 0, width: 1280, height: 520 } });

console.log('console errors:', errors.length);
for (const e of errors) console.log('  ', e);
await browser.close();
if (errors.length) process.exit(1);
