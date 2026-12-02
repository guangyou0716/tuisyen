// Headless-Chromium check of the teacher screens against a running Development app (demo seed, Seed:DemoPassword set).
// Signs in as a demo teacher (TUISYEN_USER, default aina): own timetable only, read-only roster, marking without
// make-up booking, another teacher's class refused, front-desk pages refused. Desktop and phone screenshots.
// Usage: DEMO_PASSWORD=... BASE=http://localhost:5080 OUT=docs node tools/ui-check-teacher.mjs
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const user = process.env.TUISYEN_USER ?? 'aina';
const browser = await chromium.launch();
const errors = [];
const watch = p => { p.on('console', m => { if (m.type() === 'error') errors.push(m.text()); }); p.on('pageerror', e => errors.push(String(e))); return p; };
const text = async (p, sel) => (await p.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();

const t = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 860 } }, user));
const mine = await (await t.request.get(`${base}/api/classes`)).json();
const all = new Set(mine.map(c => c.teacher.name));
console.log(`${user} lands on`, new URL(t.url()).pathname, '|', await text(t, 'h1'), '| nav:', await text(t, 'header nav'), '| own classes (API):', mine.length, [...all].join(', '));
const first = mine.find(c => c.active !== false) ?? mine[0];
await t.goto(`${base}/?day=${first.day}`);
const blocks = t.locator('a.block');
console.log('timetable blocks:', await blocks.count(), '| "+ New class" links:', await t.getByText('+ New class').count(), '| first block ->', await blocks.first().getAttribute('href'));
await t.screenshot({ path: `${out}/teacher-timetable.png`, fullPage: false });

// Attendance: mark the first student present (if there is a markable session), no make-up booking buttons.
await t.goto(`${base}/classes/${first.id}/attendance`);
await t.waitForSelector('h1');
await t.waitForTimeout(800); // interactive circuit
const markable = t.locator('button.markbtn.present:not([disabled])');
if (await markable.count()) {
  await markable.first().click();
  await t.locator('button.markbtn.present[aria-pressed="true"]').first().waitFor();
  console.log('marked present:', await text(t, '.notice'));
} else {
  console.log('no markable session today:', await text(t, '.sub'));
}
console.log('"Book make-up" buttons:', await t.getByRole('button', { name: 'Book make-up' }).count());
await t.screenshot({ path: `${out}/teacher-attendance.png`, fullPage: false });

// Roster: read-only.
await t.goto(`${base}/classes/${first.id}/roster`);
await t.waitForSelector('h1');
console.log('roster:', await text(t, 'h1'), '| enrol panel:', await t.getByText('Enrol a student').count(), '| Withdraw buttons:', await t.getByRole('button', { name: 'Withdraw' }).count(), '| Edit class:', await t.getByText('Edit class').count());

// Someone else's class and the front-desk pages.
const admin = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 720 } }, 'admin'));
const every = await (await admin.request.get(`${base}/api/classes`)).json();
const other = every.find(c => !mine.some(m => m.id === c.id));
await t.goto(`${base}/classes/${other.id}/attendance`);
await t.waitForSelector('[role=alert]');
console.log('other class attendance:', await text(t, '[role=alert]'));
await t.goto(`${base}/classes/${other.id}/roster`);
await t.waitForSelector('[role=alert]');
console.log('other class roster:', await text(t, '[role=alert]'));
for (const url of ['/students', '/classes/new', `/classes/${first.id}`]) {
  await t.goto(`${base}${url}`);
  console.log(`teacher ${url} ->`, new URL(t.url()).pathname);
}

// Phone: the timetable and the marking sheet still fit.
const phone = watch(await newSignedInPage(browser, base, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }, user));
await phone.goto(`${base}/classes/${first.id}/attendance`);
await phone.waitForSelector('h1');
await phone.waitForTimeout(500);
const overflow = await phone.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
console.log('phone horizontal overflow px:', overflow);
await phone.screenshot({ path: `${out}/teacher-attendance-phone.png`, fullPage: false });

console.log('console errors:', errors.length);
for (const e of errors) console.log('  ', e);
await browser.close();
if (errors.length || overflow > 0) process.exit(1);
