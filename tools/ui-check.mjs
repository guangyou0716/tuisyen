// Headless-Chromium check of the staff UI against a running Development app (demo seed, fresh database).
// Usage: npm install --no-save playwright && npx playwright install chromium
//        BASE=http://localhost:5080 OUT=docs node tools/ui-check.mjs
// The demo seed is relative to today, so "this week" always has the seeded classes.
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const browser = await chromium.launch();
const page = await newSignedInPage(browser, base, { viewport: { width: 1280, height: 860 }, deviceScaleFactor: 1 });
const errors = [];
page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
page.on('pageerror', e => errors.push(String(e)));

await page.goto(`${base}/?day=Monday`);
await page.getByRole('heading', { name: 'Timetable' }).waitFor();
await page.screenshot({ path: `${out}/timetable.png`, fullPage: false });
console.log('blocks on Monday:', await page.locator('.block').count());

// Phone width
const phone = await newSignedInPage(browser, base, { viewport: { width: 390, height: 844 }, deviceScaleFactor: 2 });
await phone.goto(`${base}/?day=Saturday`);
await phone.screenshot({ path: `${out}/timetable-phone.png` });

// New class that clashes with Form 4 Add Maths (Teacher Aina, Room B, Mon 16:00-17:30)
await page.goto(`${base}/classes/new?day=Monday&room=2`);
await page.waitForFunction(() => window.Blazor !== undefined);
await page.waitForTimeout(1500); // circuit up
await page.getByLabel('Class name').fill('Form 4 Add Maths (extra)');
await page.getByLabel('Level').fill('Form 4');
await page.getByLabel('Subject').selectOption({ label: 'Additional Mathematics' });
await page.getByLabel('Teacher').selectOption({ label: 'Teacher Aina (demo)' });
await page.getByLabel('Starts').fill('17:00');
await page.getByLabel('Ends').fill('18:00');
await page.getByLabel('Ends').blur();
await page.locator('.clashes li').nth(1).waitFor();
console.log('clash panel:', (await page.locator('.checkpanel').innerText()).replace(/\s+/g, ' '));
console.log('save disabled while clashing:', await page.getByRole('button', { name: 'Save class' }).isDisabled());
await page.screenshot({ path: `${out}/class-form-clash.png` });

// Move to a free slot: Sunday 10:00-11:00
await page.getByLabel('Day').selectOption('Sunday');
await page.getByLabel('Starts').fill('10:00');
await page.getByLabel('Ends').fill('11:00');
await page.getByLabel('Ends').blur();
await page.locator('.fits').waitFor();
console.log('fits:', await page.locator('.fits').innerText());
await page.getByRole('button', { name: 'Save class' }).click();
await page.waitForURL(/saved=/);
await page.locator('.notice.ok').waitFor();
console.log('after save:', page.url(), '|', await page.locator('.notice.ok').innerText());
console.log('highlighted block:', await page.locator('.block.just-saved .bname').innerText());

console.log('console errors:', errors.length ? errors : 'none');
await browser.close();
