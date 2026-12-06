// Headless-Chromium check of the admin management screens against a running Development app (demo seed,
// Seed:DemoPassword set): teachers and rooms (/manage) and staff accounts (/staff). Changes the demo data
// (adds a teacher "Teacher Farid (demo)" and a sign-in "farid", and finally resets the admin's own password), so run it
// against a throw-away database.
// Usage: DEMO_PASSWORD=... BASE=http://localhost:5080 OUT=docs node tools/ui-check-admin.mjs
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const browser = await chromium.launch();
const errors = [];
const watch = p => { p.on('console', m => { if (m.type() === 'error') errors.push(m.text()); }); p.on('pageerror', e => errors.push(String(e))); return p; };
const text = async (p, sel) => (await p.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();
const fail = msg => { console.log('FAIL:', msg); process.exitCode = 1; };
// Waits for the notice that answers this action (an earlier one may still be showing).
const notice = async (p, kind, hasText) => { const n = p.locator(`.notice.${kind}`).filter({ hasText }).first(); await n.waitFor(); return (await n.innerText()).replace(/\s+/g, ' ').trim(); };
const row = (p, section, name) => p.locator(`section[aria-labelledby="${section}"] ul.people > li`).filter({ hasText: name }).first();
const ready = async p => { await p.waitForSelector('h1'); await p.waitForTimeout(900); }; // interactive circuit

const a = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 900 } }, 'admin'));
console.log('nav:', await text(a, 'header nav'));
await a.goto(`${base}/manage`);
await ready(a);
console.log('manage:', await text(a, 'h1'), '|', await text(a, '.sub'));

// Retiring a teacher who still has classes is refused, naming the classes.
const busyTeacher = a.locator('section[aria-labelledby="teachers-h"] ul.people > li').filter({ hasText: /\d+ coming class/ }).first();
const busyName = await text(busyTeacher, 'strong');
await busyTeacher.getByRole('button', { name: 'Retire' }).click();
const refused = await notice(a, 'bad', 'still teaches');
console.log('retire busy teacher:', refused, '| class links:', await a.locator('.notice.bad ul.blocking a').count());
if (!refused.includes('still teaches')) fail('retire refusal text');

// Add a teacher (empty name first), retire, bring back, rename.
await a.getByRole('button', { name: 'Add teacher' }).click();
await a.locator('section[aria-labelledby="teachers-h"] .addrow .fielderror').waitFor();
console.log('empty teacher name:', await text(a, 'section[aria-labelledby="teachers-h"] .addrow .fielderror'));
await a.getByLabel('New teacher').fill('Teacher Farid (demo)');
await a.getByRole('button', { name: 'Add teacher' }).click();
console.log('add teacher:', await notice(a, 'ok', 'Added Teacher Farid'));
await row(a, 'teachers-h', 'Teacher Farid (demo)').getByRole('button', { name: 'Retire' }).click();
await a.locator('section[aria-labelledby="teachers-h"] li.retired').filter({ hasText: 'Teacher Farid' }).waitFor();
console.log('retire free teacher:', await notice(a, 'ok', 'is retired'));
await row(a, 'teachers-h', 'Teacher Farid (demo)').getByRole('button', { name: 'Bring back' }).click();
await row(a, 'teachers-h', 'Teacher Farid (demo)').getByRole('button', { name: 'Retire' }).waitFor();
console.log('bring back:', await notice(a, 'ok', 'is back'));
await row(a, 'teachers-h', 'Teacher Farid (demo)').getByRole('button', { name: 'Rename' }).click();
await a.locator('section[aria-labelledby="teachers-h"] .inlineedit input').fill('Teacher Farid B (demo)');
await a.locator('section[aria-labelledby="teachers-h"] .inlineedit').getByRole('button', { name: 'Save' }).click();
console.log('rename:', await notice(a, 'ok', 'Renamed to'));

// Room seats cannot go below a class that still meets there.
const busyRoom = a.locator('section[aria-labelledby="rooms-h"] ul.people > li').filter({ hasText: /\d+ coming class/ }).first();
await busyRoom.getByRole('button', { name: 'Edit' }).click();
const edit = a.locator('section[aria-labelledby="rooms-h"] .inlineedit');
console.log('room hint:', await text(edit, '.hint'));
await edit.getByLabel('Seats').fill('1');
await edit.getByRole('button', { name: 'Save' }).click();
await edit.locator('.fielderror').waitFor();
console.log('seat cut:', await text(edit, '.fielderror'));
await edit.getByRole('button', { name: 'Cancel' }).click();
await a.screenshot({ path: `${out}/admin-manage.png`, fullPage: true });

// Staff accounts.
await a.goto(`${base}/staff`);
await ready(a);
const mine = a.locator('ul.people > li').filter({ hasText: '(you)' });
console.log('staff:', await text(a, '.sub'), '| own row Turn off buttons:', await mine.getByRole('button', { name: 'Turn off' }).count());
if (await mine.getByRole('button', { name: 'Turn off' }).count()) fail('own account can be turned off');
await a.locator('aside select').selectOption({ label: 'Teacher Farid B (demo)' });
await a.waitForTimeout(300);
console.log('suggested name:', await a.getByLabel('Name staff see').inputValue());
await a.getByLabel('User name').fill('Farid');
await a.getByLabel('First password').fill('short');
await a.getByRole('button', { name: 'Add sign-in' }).click();
await a.locator('aside .fielderror').first().waitFor();
console.log('weak password:', await text(a, 'aside .fielderror'));
const first = `farid-${Math.random().toString(36).slice(2, 10)}-pw`;
await a.getByLabel('First password').fill(first);
await a.getByRole('button', { name: 'Add sign-in' }).click();
console.log('add sign-in:', await notice(a, 'ok', 'Added sign-in farid'));

const signIn = async (user, password) => {
  const ctx = await browser.newContext({ viewport: { width: 1280, height: 720 } });
  const p = watch(await ctx.newPage());
  await p.goto(`${base}/login`);
  await p.getByLabel('User name').fill(user);
  await p.getByLabel('Password').fill(password);
  await p.getByRole('button', { name: 'Sign in' }).click();
  await p.waitForLoadState('networkidle');
  return p;
};
const farid = await signIn('farid', first);
console.log('farid signed in ->', new URL(farid.url()).pathname, '|', await text(farid, 'h1'));

const faridRow = () => a.locator('ul.people > li').filter({ hasText: 'farid ·' }).first();
await faridRow().getByRole('button', { name: 'Turn off' }).click();
await faridRow().getByRole('button', { name: /Yes, turn off farid/ }).click();
console.log('turn off:', await notice(a, 'ok', 'turned off'));
await farid.reload();
console.log('farid after turn off ->', new URL(farid.url()).pathname);
if (!new URL(farid.url()).pathname.startsWith('/login')) fail('turned-off account still in');
await faridRow().getByRole('button', { name: 'Turn on' }).click();
console.log('turn on:', await notice(a, 'ok', 'turned on again'));
await faridRow().getByRole('button', { name: 'Reset password' }).click();
const second = `farid-${Math.random().toString(36).slice(2, 10)}-new`;
await a.getByLabel(/New password for farid/).fill(second);
await a.getByRole('button', { name: 'Set password', exact: true }).click();
console.log('reset:', await notice(a, 'ok', 'New password set'));
const again = await signIn('farid', second);
console.log('farid with new password ->', new URL(again.url()).pathname);
await a.screenshot({ path: `${out}/admin-staff.png`, fullPage: true });

// Phone: both screens fit.
const phone = watch(await newSignedInPage(browser, base, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }, 'admin'));
let overflow = 0;
for (const url of ['/manage', '/staff']) {
  await phone.goto(`${base}${url}`);
  await ready(phone);
  const o = await phone.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  overflow = Math.max(overflow, o);
  console.log(`phone ${url} horizontal overflow px:`, o);
}
await phone.screenshot({ path: `${out}/admin-staff-phone.png`, fullPage: false });

// Every nav link is on screen (the admin nav has 5 links) on a phone and a tablet.
for (const width of [390, 768]) {
  await phone.setViewportSize({ width, height: 844 });
  await phone.goto(`${base}/staff`);
  await ready(phone);
  const cut = await phone.evaluate(() => [...document.querySelectorAll('header nav a')]
    .filter(a => { const r = a.getBoundingClientRect(); return r.right > window.innerWidth || r.left < 0; }).map(a => a.textContent.trim()));
  console.log(`nav at ${width}px, links off screen:`, cut.length ? cut.join(', ') : 'none');
  if (cut.length) fail(`nav cut at ${width}px`);
}

// Resetting your own password signs you out (last: the admin's demo password changes here).
await a.goto(`${base}/staff`);
await ready(a);
await a.locator('ul.people > li').filter({ hasText: '(you)' }).getByRole('button', { name: 'Reset password' }).click();
console.log('own reset hint:', await text(a, '.inlineedit .hint'));
await a.getByLabel(/New password for admin/).fill(`admin-${Math.random().toString(36).slice(2, 10)}-new`);
await Promise.all([a.waitForURL(u => new URL(u).pathname === '/login'), a.getByRole('button', { name: 'Set password', exact: true }).click()]);
console.log('own reset ->', new URL(a.url()).pathname, '|', await notice(a, 'ok', 'password was changed'));


const t = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 720 } }, 'aina'));
for (const url of ['/manage', '/staff']) {
  await t.goto(`${base}${url}`);
  console.log(`teacher ${url} ->`, new URL(t.url()).pathname);
}

console.log('console errors:', errors.length);
for (const e of errors) console.log('  ', e);
await browser.close();
if (errors.length || overflow > 0) process.exit(1);
