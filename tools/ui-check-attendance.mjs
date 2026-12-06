// Headless-Chromium check of the attendance screen against a running Development app
// (demo seed, fresh database). Usage as tools/ui-check.mjs:
//        BASE=http://localhost:5080 OUT=docs node tools/ui-check-attendance.mjs
// The seed marked "Form 4 Add Maths" at its last session: Marcus absent with an open make-up credit,
// Owen absent with his credit booked into the weekend class.
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const browser = await chromium.launch();
const page = await newSignedInPage(browser, base, { viewport: { width: 1180, height: 820 }, deviceScaleFactor: 1 }); // tablet, landscape
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
page.on('pageerror', e => errors.push(String(e)));
const text = async sel => (await page.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();
const circuit = async () => { await page.waitForFunction(() => window.Blazor !== undefined); await page.waitForTimeout(1500); };
const row = name => page.locator('li.markrow').filter({ hasText: name });
const api = async path => (await page.request.get(`${base}${path}`)).json();

const classes = await api('/api/classes');
const am = classes.find(c => c.name === 'Form 4 Add Maths');
const sessions = await api(`/api/classes/${am.id}/sessions`);
// The seed marked the last session before today; on a Monday the latest session is today's (not marked yet).
const today = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kuala_Lumpur' });
const seeded = sessions.dates.filter(d => d < today).at(-1);
await page.goto(`${base}/classes/${am.id}/attendance/${seeded}`);
await circuit();
console.log('date:', await page.locator('.datepick select').inputValue(), '(seeded', seeded + ', latest', sessions.latest + ')');
console.log('summary:', await text('.marksum'));
console.log('owen:', await text(`li.markrow:has-text("Owen") .credit`));
await page.screenshot({ path: `${out}/attendance.png`, fullPage: true });

// Book Marcus's open credit into the first offered session.
await row('Marcus').getByRole('button', { name: 'Book make-up' }).click();
await page.locator('.choices').waitFor();
console.log('options:', await page.locator('.optionlist li').count(), '|', await text('.optionlist li'));
await page.screenshot({ path: `${out}/attendance-makeup.png`, fullPage: true });
await page.locator('.optionlist li').first().getByRole('button', { name: 'Book' }).click();
await page.getByText('is booked into').waitFor();
console.log('booked:', await text('.notice'), '|', await text(`li.markrow:has-text("Marcus") .credit`));

// Two quick taps on one row: the row is locked while saving, so the last tap wins.
const alya = row('Alya');
await alya.getByRole('button', { name: 'Absent' }).click();
await alya.getByRole('button', { name: 'Present' }).click();
await page.waitForTimeout(800);
const sheet = await api(`/api/classes/${am.id}/sessions/${seeded}`);
const alyaRow = sheet.students.find(s => s.student.name.startsWith('Alya'));
console.log('alya after two taps:', alyaRow.mark, '| credit:', alyaRow.credit?.state ?? 'none');

// Previous session: nobody marked yet; "Mark the rest present".
await page.getByRole('link', { name: /^Previous session/ }).click();
await page.getByRole('button', { name: 'Mark the rest present' }).waitFor();
await page.waitForTimeout(500);
await page.getByRole('button', { name: 'Mark the rest present' }).click();
await page.getByText(/marked present\.$/).waitFor();
console.log('previous:', await page.locator('.datepick select').inputValue(), '|', await text('.marksum'));

// A coming session: shows who is coming, buttons off.
const coming = sessions.dates.find(d => d > today);
await page.goto(`${base}/classes/${am.id}/attendance/${coming}`);
await circuit();
console.log('coming:', coming, '|', await text('.notice.info'), '| enabled buttons:', await page.locator('.markbtn:enabled').count());

// A date that is not a session.
await page.goto(`${base}/classes/${am.id}/attendance/2026-12-01`);
console.log('not a session:', await text('.notice.bad'));

// Phone width
const phone = await newSignedInPage(browser, base, { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
phone.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
await phone.goto(`${base}/classes/${am.id}/attendance/${seeded}`);
await phone.waitForTimeout(1500);
await phone.screenshot({ path: `${out}/attendance-phone.png`, fullPage: false });

console.log('console errors:', errors.length ? errors : 'none');
await browser.close();
