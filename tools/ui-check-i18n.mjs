// Headless-Chromium check of the staff UI in English, Bahasa Melayu and Simplified Chinese against a running
// Development app (demo seed, Seed:DemoPassword set). For each language: switch with the header buttons on the
// sign-in page, sign in, open the timetable, teachers and rooms, and staff accounts at 1280 px and 390 px, check the
// page language, headings, that a server refusal comes back in that language, that nothing overflows sideways and
// that the console stays clean. A teacher sees "My timetable", their own attendance sheet and the "not for this account"
// page in that language.
// The class form (I20-8b): headings, a seeded class's edit page says it fits, then a new class in the same room and
// time shows the live clash panel and a field error in that language (nothing is saved).
// Roster, attendance and students (I20-8b-2): section headings and mark buttons in that language, no English left;
// "Book make-up" opens the session choices in that language (then closes); an empty Add student shows the
// translated field errors (nothing is written).
// Read-only apart from the language cookie (the refused retire changes nothing, the class form is never saved).
// Usage: DEMO_PASSWORD=... BASE=http://127.0.0.1:5081 OUT=docs node tools/ui-check-i18n.mjs
import { chromium } from 'playwright';
const base = process.env.BASE ?? 'http://127.0.0.1:5081';
const out = process.env.OUT ?? 'docs';
const password = process.env.DEMO_PASSWORD;
if (!password) throw new Error('Set DEMO_PASSWORD to the Seed:DemoPassword the app was started with.');

const langs = [
  { code: 'en', button: 'EN', login: 'Staff sign-in', timetable: 'Timetable', mine: 'My timetable', manage: 'Teachers and rooms', staff: 'Staff accounts', refusal: 'still teaches', coming: /\d+ coming class/, denied: 'Not for this account', signOut: 'Sign out',
    newClass: 'New class', editClass: 'Edit class', checkTitle: 'Timetable check', fits: 'Fits.', clash: /Double-booked with 1 class/, sameRoom: 'same room:', endAfter: 'The class must end after it starts.',
    students: 'Students', studentName: 'Give the student\'s name', waitingList: 'Waiting list', enrolled: 'Enrolled', attendance: 'Attendance', marks: ['Present', 'Late', 'Absent'], choices: /Same subject and level|No session of the same subject/, english: [] },
  { code: 'ms', button: 'BM', login: 'Log masuk kakitangan', timetable: 'Jadual waktu', mine: 'Jadual waktu saya', manage: 'Guru dan bilik', staff: 'Akaun kakitangan', refusal: 'masih mengajar', coming: /\d+ kelas masih berjalan/, denied: 'Bukan untuk akaun ini', signOut: 'Log keluar',
    newClass: 'Kelas baharu', editClass: 'Sunting kelas', checkTitle: 'Semakan jadual waktu', fits: 'Muat.', clash: /Bertindih dengan 1 kelas/, sameRoom: 'bilik yang sama:', endAfter: 'Kelas mesti tamat selepas ia bermula.',
    students: 'Pelajar', studentName: 'Berikan nama pelajar', waitingList: 'Senarai menunggu', enrolled: 'Berdaftar', attendance: 'Kehadiran', marks: ['Hadir', 'Lewat', 'Tidak hadir'], choices: /Subjek dan tahap yang sama|Tiada sesi bagi subjek/,
    english: ['Waiting list', 'Enrolled', 'Seat offers', 'Enrol a student', 'not marked', 'Book make-up', 'All students', 'School year', 'Add student'] },
  { code: 'zh-Hans', button: '中文', login: '员工登录', timetable: '课表', mine: '我的课表', manage: '老师与教室', staff: '员工账号', refusal: '仍在教', coming: /\d+ 个仍在上的班级/, denied: '此账号无权访问', signOut: '退出登录',
    newClass: '新增班级', editClass: '编辑班级', checkTitle: '课表检查', fits: '可以安排。', clash: /与 1 个班级时间冲突/, sameRoom: '同一间教室：', endAfter: '结束时间须晚于开始时间。',
    students: '学生', studentName: '请输入学生姓名', waitingList: '候补名单', enrolled: '已报名', attendance: '考勤', marks: ['出席', '迟到', '缺席'], choices: /同科目同年级|没有同科目同年级/,
    english: ['Waiting list', 'Enrolled', 'Seat offers', 'Enrol a student', 'not marked', 'Book make-up', 'All students', 'School year', 'Add student', 'Attendance', 'Roster'] },
];

const browser = await chromium.launch();
const errors = [];
let failures = 0;
const fail = msg => { console.log('FAIL:', msg); failures++; process.exitCode = 1; };
const check = (ok, msg) => { if (!ok) fail(msg); };
const watch = p => { p.on('console', m => { if (m.type() === 'error') errors.push(`${p.url()}: ${m.text()}`); }); p.on('pageerror', e => errors.push(String(e))); return p; };
const h1 = async p => (await p.locator('h1').first().innerText()).trim();

// Page width vs viewport, and whether the header controls are fully on screen.
const layout = p => p.evaluate(() => {
  const w = document.documentElement.clientWidth;
  const off = [...document.querySelectorAll('header nav a, header .langs button, header .signout button')]
    .filter(e => { const r = e.getBoundingClientRect(); return r.left < 0 || r.right > w + 0.5; }).map(e => e.textContent.trim());
  return { overflow: document.documentElement.scrollWidth - w, off };
});

async function signIn(context, lang, user) {
  const p = watch(await context.newPage());
  await p.goto(`${base}/login`);
  await Promise.all([p.waitForURL(/\/login/), p.locator('header .langs').getByRole('button', { name: lang.button, exact: true }).click()]);
  await p.waitForLoadState('load');
  const htmlLang = await p.getAttribute('html', 'lang');
  check(htmlLang === lang.code, `${lang.code}: login page lang=${htmlLang}`);
  check(await h1(p) === lang.login, `${lang.code}: login heading ${await h1(p)}`);
  await p.locator('input[autocomplete="username"]').fill(user);
  await p.locator('input[autocomplete="current-password"]').fill(password);
  await Promise.all([p.waitForURL(u => !new URL(u).pathname.startsWith('/login')), p.locator('form button[type="submit"].primary').click()]);
  return p;
}

// Edit page of the first class on the timetable (it fits), then a new class copying its room, day and time:
// the live check shows the clash in this language; an end before the start gives a translated field error.
async function classForm(p, lang, width) {
  const card = p.locator('a[href^="/classes/"]:not([href*="new"])').first();
  const href = await card.getAttribute('href');
  await p.goto(`${base}${href}`);
  await p.locator('.checkpanel .fits').waitFor();
  check(await h1(p) === lang.editClass, `${lang.code} edit heading ${await h1(p)}`);
  check((await p.locator('.checkpanel h2').innerText()).trim() === lang.checkTitle, `${lang.code} check title`);
  check((await p.locator('.checkpanel .fits').innerText()).includes(lang.fits), `${lang.code} fits text`);
  const selects = p.locator('form.card select');
  const room = await selects.nth(2).inputValue();
  const day = await selects.nth(3).inputValue();
  const times = p.locator('form.card input[type="time"]');
  const start = await times.nth(0).inputValue();
  const end = await times.nth(1).inputValue();
  let { overflow } = await layout(p);
  check(overflow <= 0, `${lang.code} ${width}px edit class overflows by ${overflow}px`);

  await p.goto(`${base}/classes/new?day=${day}&room=${room}`);
  await p.waitForSelector('form.card select');
  await p.waitForTimeout(900); // interactive circuit
  check(await h1(p) === lang.newClass, `${lang.code} new heading ${await h1(p)}`);
  const text = p.locator('form.card input:not([type])');
  await text.nth(0).fill('UI check clash probe');
  await text.nth(0).dispatchEvent('change');
  await text.nth(1).fill('Form 4');
  await text.nth(1).dispatchEvent('change');
  await selects.nth(0).selectOption(await selects.nth(0).locator('option').nth(1).getAttribute('value'));
  const teacher = await selects.nth(1).locator('option').nth(1).getAttribute('value');
  await selects.nth(1).selectOption(teacher);
  await times.nth(0).fill(start);
  await times.nth(0).dispatchEvent('change');
  await times.nth(1).fill(end);
  await times.nth(1).dispatchEvent('change');
  const head = p.locator('.checkpanel .clashhead');
  await head.waitFor();
  const said = (await head.innerText()).trim();
  const kinds = (await p.locator('.checkpanel .kind').allInnerTexts()).join(' | ');
  console.log(`  class form ${lang.code} ${width}px: "${said}" kinds: ${kinds}`);
  check(lang.clash.test(said), `${lang.code} clash head "${said}"`);
  check(kinds.includes(lang.sameRoom), `${lang.code} clash kinds "${kinds}"`);
  await times.nth(1).fill('08:00');
  await times.nth(1).dispatchEvent('change');
  await p.locator('.fielderror', { hasText: lang.endAfter }).waitFor();
  ({ overflow } = await layout(p));
  check(overflow <= 0, `${lang.code} ${width}px new class overflows by ${overflow}px`);
  if (width === 390 && lang.code === 'zh-Hans') await p.screenshot({ path: `${out}/i18n-zh-class-form-phone.png`, fullPage: true });
}

// Roster and attendance of the first class on the timetable, then the students page.
async function staffPages(p, lang, width) {
  const href = await p.locator('a[href^="/classes/"]:not([href*="new"])').first().getAttribute('href');
  const id = href.match(/\/classes\/(\d+)/)[1];
  const leftovers = text => lang.english.filter(e => text.includes(e));
  const settle = async () => { await p.waitForSelector('h1'); await p.waitForTimeout(900); };

  await p.goto(`${base}/classes/${id}/roster`);
  await settle();
  const roster = await p.locator('main').innerText();
  const h2s = (await p.locator('main h2').allInnerTexts()).map(t => t.replace(/\s*\d+$/, '').trim());
  let { overflow } = await layout(p);
  console.log(`  roster ${lang.code} ${width}px: h2=[${h2s.join(' | ')}] overflow=${overflow}px`);
  check(h2s.includes(lang.waitingList) && h2s.includes(lang.enrolled), `${lang.code} roster headings ${h2s.join(', ')}`);
  check(leftovers(roster).length === 0, `${lang.code} roster English left: ${leftovers(roster).join(', ')}`);
  check(overflow <= 0, `${lang.code} ${width}px roster overflows by ${overflow}px`);

  await p.goto(`${base}/classes/${id}/attendance`);
  await settle();
  // walk back to a session with an open make-up credit (the demo seed has one), at most 4 sessions
  for (let i = 0; i < 4 && await p.locator('.creditactions button.primary').count() === 0; i++) {
    const prev = p.locator('nav.sessionnav a').first();
    if (await prev.count() === 0) break;
    await prev.click();
    await p.waitForTimeout(700);
  }
  const att = await p.locator('main').innerText();
  const sub = (await p.locator('.toolbar .sub').innerText()).trim();
  const buttons = (await p.locator('.markrow').first().locator('.markbtn').allInnerTexts()).map(t => t.trim());
  check(sub.startsWith(lang.attendance), `${lang.code} attendance sub "${sub}"`);
  check(buttons.join('|') === lang.marks.join('|'), `${lang.code} mark buttons ${buttons.join('|')}`);
  check(leftovers(att).length === 0, `${lang.code} attendance English left: ${leftovers(att).join(', ')}`);
  let choices = '';
  if (width === 1280 && await p.locator('.creditactions button.primary').count() > 0) {
    await p.locator('.creditactions button.primary').first().click();
    const region = p.locator('.choices');
    await region.waitFor();
    choices = (await region.locator('p.sub').innerText()).trim();
    check(lang.choices.test(choices), `${lang.code} make-up choices "${choices}"`);
    await region.locator('button.ghost').last().click(); // Close
  }
  ({ overflow } = await layout(p));
  console.log(`  attendance ${lang.code} ${width}px: "${sub}" marks=[${buttons.join(' ')}] choices="${choices.slice(0, 60)}" overflow=${overflow}px`);
  check(overflow <= 0, `${lang.code} ${width}px attendance overflows by ${overflow}px`);
  if (width === 390 && lang.code === 'ms') await p.screenshot({ path: `${out}/i18n-ms-attendance-phone.png`, fullPage: true });

  await p.goto(`${base}/students`);
  await settle();
  check(await h1(p) === lang.students, `${lang.code} students heading ${await h1(p)}`);
  await p.locator('aside form button[type="submit"]').click();
  const err = p.locator('aside .fielderror').first();
  await err.waitFor();
  const said = (await err.innerText()).trim();
  const studentsText = await p.locator('main').innerText();
  ({ overflow } = await layout(p));
  console.log(`  students ${lang.code} ${width}px: empty add -> "${said}" overflow=${overflow}px`);
  check(said.startsWith(lang.studentName), `${lang.code} students field error "${said}"`);
  check(leftovers(studentsText).length === 0, `${lang.code} students English left: ${leftovers(studentsText).join(', ')}`);
  check(overflow <= 0, `${lang.code} ${width}px students overflows by ${overflow}px`);
}

for (const lang of langs) {
  for (const width of [1280, 390]) {
    const context = await browser.newContext({ viewport: { width, height: 900 } });
    const p = await signIn(context, lang, 'admin');
    const pages = [['/', lang.timetable], ['/manage', lang.manage], ['/staff', lang.staff]];
    for (const [path, heading] of pages) {
      await p.goto(`${base}${path}`);
      await p.waitForSelector('h1');
      await p.waitForTimeout(path === '/' ? 200 : 900); // interactive circuit
      const got = await h1(p);
      const { overflow, off } = await layout(p);
      console.log(`${lang.code} ${width}px ${path}: h1="${got}" lang=${await p.getAttribute('html', 'lang')} overflow=${overflow}px offscreen=[${off.join(', ')}]`);
      check(got === heading, `${lang.code} ${path} heading "${got}"`);
      check(overflow <= 0, `${lang.code} ${width}px ${path} overflows by ${overflow}px`);
      check(off.length === 0, `${lang.code} ${width}px ${path} header controls off screen: ${off.join(', ')}`);
      if (width === 1280 && path === '/') {
        console.log(`  nav: ${(await p.locator('header nav').innerText()).replace(/\s+/g, ' ')} | ${await p.locator('.toolbar .sub').innerText()} | tabs: ${(await p.locator('.daytabs .dname').allInnerTexts()).join(' ')}`);
      }

      if (path === '/manage' && width === 1280) {
        // a teacher with coming classes: retiring is refused (nothing changes); buttons are Rename, Retire
        const busy = p.locator('section[aria-labelledby="teachers-h"] ul.people > li').filter({ hasText: lang.coming }).first();
        await busy.locator('.rowactions button').nth(1).click();
        const n = p.locator('.notice.bad').first();
        await n.waitFor();
        const said = (await n.innerText()).replace(/\s+/g, ' ').trim();
        console.log(`  refusal: ${said.slice(0, 140)}`);
        check(said.includes(lang.refusal), `${lang.code} refusal not localized: ${said}`);
      }

      if (path === '/') {
        await staffPages(p, lang, width);
        await p.goto(`${base}${path}`);
        await p.waitForSelector('h1');
        await classForm(p, lang, width);
        await p.goto(`${base}${path}`);
        await p.waitForSelector('h1');
      }

      if (width === 1280 && lang.code === 'ms' && path === '/') await p.screenshot({ path: `${out}/i18n-ms-timetable.png` });
      if (width === 390 && lang.code === 'zh-Hans' && path === '/manage') await p.screenshot({ path: `${out}/i18n-zh-manage-phone.png`, fullPage: true });
    }

    await context.close();
  }

  // A teacher: own timetable, and the admin-only page says no, in the same language.
  const context = await browser.newContext({ viewport: { width: 390, height: 900 } });
  const t = await signIn(context, lang, 'aina');
  check(await h1(t) === lang.mine, `${lang.code} teacher heading ${await h1(t)}`);
  // the teacher's own attendance sheet (no front-desk buttons) in the same language
  const own = await t.locator('a[href$="/attendance"]').first().getAttribute('href');
  await t.goto(`${base}${own}`);
  await t.waitForSelector('.toolbar .sub');
  await t.waitForTimeout(900);
  const tsub = (await t.locator('.toolbar .sub').innerText()).trim();
  const tmain = await t.locator('main').innerText();
  const tleft = lang.english.filter(e => tmain.includes(e));
  console.log(`${lang.code} teacher attendance: "${tsub}" book buttons=${await t.locator('.creditactions button').count()}`);
  check(tsub.startsWith(lang.attendance), `${lang.code} teacher attendance sub "${tsub}"`);
  check(await t.locator('.creditactions button').count() === 0, `${lang.code} teacher sees make-up buttons`);
  check(tleft.length === 0, `${lang.code} teacher attendance English left: ${tleft.join(', ')}`);
  await t.goto(`${base}/staff`);
  await t.waitForURL(/\/denied/);
  check(await h1(t) === lang.denied, `${lang.code} denied heading ${await h1(t)}`);
  check((await t.locator('header .signout button').innerText()).trim() === lang.signOut, `${lang.code} sign-out label`);
  const { overflow } = await layout(t);
  console.log(`${lang.code} teacher: "${lang.mine}" ok, /staff -> "${await h1(t)}", overflow=${overflow}px`);
  check(overflow <= 0, `${lang.code} teacher page overflows`);
  await context.close();
}

// The sign-in page in Chinese on a phone, for the README.
{
  const context = await browser.newContext({ viewport: { width: 390, height: 760 }, locale: 'zh-CN' });
  const p = watch(await context.newPage());
  await p.goto(`${base}/login`);
  check(await p.getAttribute('html', 'lang') === 'zh-Hans', 'zh-CN browser does not get Chinese');
  await p.screenshot({ path: `${out}/i18n-zh-login-phone.png` });
  await context.close();
}

await browser.close();
console.log(`console errors: ${errors.length}`);
for (const e of errors) console.log('  ', e);
if (errors.length) fail('console errors');
console.log(failures ? `${failures} failure(s)` : 'all checks ok');
