// Headless-Chromium check of the roster and students screens against a running Development app
// (demo seed, fresh database). Usage as tools/ui-check.mjs:
//        BASE=http://localhost:5080 OUT=docs node tools/ui-check-roster.mjs
// The seed has "Form 1 Bahasa Melayu" full: 7 enrolled, 1 seat on offer, 3 waiting.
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
const circuit = async () => { await page.waitForFunction(() => window.Blazor !== undefined); await page.waitForTimeout(1500); };

const classes = await (await page.request.get(`${base}/api/classes`)).json();
const bm = classes.find(c => c.name === 'Form 1 Bahasa Melayu');
await page.goto(`${base}/classes/${bm.id}/roster`);
await circuit();
console.log('seats:', await text('.seatsum'));
console.log('offer:', await text('.people li.offer'));
await page.screenshot({ path: `${out}/roster.png`, fullPage: true });

// Enrol someone new into the full class: joins the waiting list at position 4.
await page.locator('.enrolpanel select').selectOption({ index: 1 });
console.log('hint:', await text('.enrolpanel .hint'));
await page.getByRole('button', { name: 'Enrol' }).click();
await page.locator('.notice').waitFor();
console.log('enrol:', await text('.notice'));

// The offered student accepts.
await page.locator('.people li.offer').getByRole('button', { name: 'Accept' }).click();
await page.getByText('accepted the seat').waitFor();
console.log('accept:', await text('.notice'), '|', await text('.seatsum'));

// Withdraw the first enrolled student (two steps); the seat is offered to the first in the queue.
const firstEnrolled = page.locator('section[aria-labelledby="enrolled-h"] li').first();
await firstEnrolled.getByRole('button', { name: 'Withdraw' }).click();
await firstEnrolled.getByRole('button', { name: /^Yes, withdraw/ }).click();
await page.getByText('withdrew').waitFor();
console.log('withdraw:', await text('.notice'), '|', await text('.seatsum'));
console.log('new offer:', await text('.people li.offer'));
console.log('queue:', await text('section[aria-labelledby="waiting-h"] ol'));
await page.screenshot({ path: `${out}/roster-after-withdraw.png`, fullPage: true });

// Phone width
const phone = await newSignedInPage(browser, base, { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
await phone.goto(`${base}/classes/${bm.id}/roster`);
await phone.screenshot({ path: `${out}/roster-phone.png`, fullPage: false });

// Students: a mistake first (no name), then a real add with a new guardian.
await page.goto(`${base}/students`);
await circuit();
await page.getByLabel('School year').fill('Form 2');
await page.getByLabel("New guardian's name").fill('Guardian 11 (demo)');
await page.getByRole('button', { name: 'Add student' }).click();
await page.locator('.fielderror').first().waitFor();
console.log('missing name:', await text('.fielderror'));
const guardiansBefore = (await (await page.request.get(`${base}/api/guardians`)).json()).length;
await page.getByLabel('Student name').fill('Zara (demo)');
await page.getByRole('button', { name: 'Add student' }).click();
await page.locator('.notice.ok').waitFor();
console.log('added:', await text('.notice.ok'), '| guardians +', (await (await page.request.get(`${base}/api/guardians`)).json()).length - guardiansBefore);
await page.getByLabel('Search').fill('zara');
await page.waitForTimeout(500);
console.log('search rows:', await page.locator('table.list tbody tr').count());
await page.getByLabel('Search').fill('');
await page.waitForTimeout(500);
await page.screenshot({ path: `${out}/students.png`, fullPage: false });

console.log('console errors:', errors.length ? errors : 'none');
await browser.close();
