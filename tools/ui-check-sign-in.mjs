// Headless-Chromium check of staff sign-in against a running Development app (demo seed, Seed:DemoPassword set).
// Usage: DEMO_PASSWORD=... BASE=http://localhost:5080 OUT=docs node tools/ui-check-sign-in.mjs
import { chromium } from 'playwright';
import { newSignedInPage } from './sign-in.mjs';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const browser = await chromium.launch();
const errors = [];
const watch = p => { p.on('console', m => { if (m.type() === 'error') errors.push(m.text()); }); p.on('pageerror', e => errors.push(String(e))); return p; };
const text = async (p, sel) => (await p.locator(sel).first().innerText()).replace(/\s+/g, ' ').trim();

// Anonymous: a staff page sends you to the sign-in form; the API says 401.
const anon = watch(await (await browser.newContext({ viewport: { width: 1280, height: 720 } })).newPage());
await anon.goto(`${base}/students`);
console.log('anonymous /students ->', new URL(anon.url()).pathname + new URL(anon.url()).search);
console.log('anonymous GET /api/classes ->', (await anon.request.get(`${base}/api/classes`)).status());
await anon.getByLabel('User name').fill('admin');
await anon.getByLabel('Password').fill('not-the-password');
await anon.getByRole('button', { name: 'Sign in' }).click();
await anon.locator('.notice.bad').waitFor();
console.log('wrong password:', await text(anon, '.notice.bad'));
await anon.screenshot({ path: `${out}/sign-in.png`, clip: { x: 0, y: 0, width: 1280, height: 560 } });

// Admin: back to the page asked for, name + sign-out in the header.
const admin = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 720 } }));
console.log('admin lands on', new URL(admin.url()).pathname, '| header:', await text(admin, '.signout'));
await admin.screenshot({ path: `${out}/signed-in-header.png`, clip: { x: 0, y: 0, width: 1280, height: 260 } });
await admin.getByRole('button', { name: 'Sign out' }).click();
await admin.waitForURL(u => new URL(u).pathname === '/login');
console.log('signed out:', await text(admin, '.notice.ok'), '| /api/auth/me ->', (await admin.request.get(`${base}/api/auth/me`)).status());

// Teacher: front-desk pages are not for them (their screens: tools/ui-check-teacher.mjs); the API shows only their own classes.
const teacher = watch(await newSignedInPage(browser, base, { viewport: { width: 1280, height: 720 } }, 'aina'));
await teacher.goto(`${base}/students`);
console.log('teacher /students ->', new URL(teacher.url()).pathname, '|', await text(teacher, 'h1'));
const own = await (await teacher.request.get(`${base}/api/classes`)).json();
console.log('teacher classes:', own.length, [...new Set(own.map(c => c.teacher.name))].join(', '));
console.log('teacher GET /api/students ->', (await teacher.request.get(`${base}/api/students`)).status());

console.log('console errors:', errors.length);
for (const e of errors) console.log('  ', e);
await browser.close();
if (errors.length) process.exit(1);
