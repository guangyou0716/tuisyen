// Real-browser check of the browser-only demo (src/Tuisyen.Demo), local or live.
// Usage: BASE=https://tuisyen-demo.guangyou.workers.dev node tools/demo-check.mjs   (needs the playwright package)
// OUT=docs also writes the README screenshots. Exits 1 on any failed step or browser console error.
import { chromium } from 'playwright';

const base = (process.env.BASE ?? 'http://127.0.0.1:8787').replace(/\/$/, '');
const out = process.env.OUT;
const password = 'demo-tuisyen'; // public demo-only password, printed on the demo's sign-in page
const problems = [];
const log = (m) => console.log(`ok  ${m}`);
const expect = async (cond, what) => { if (!(await cond)) throw new Error(`FAILED: ${what}`); log(what); };

const browser = await chromium.launch();
const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.on('console', (m) => { if (m.type() === 'error') problems.push(`console: ${m.text()}`); });
page.on('pageerror', (e) => problems.push(`pageerror: ${e.message}`));
page.on('requestfailed', (r) => problems.push(`requestfailed: ${r.url()} ${r.failure()?.errorText}`));
page.on('response', (r) => { if (r.status() >= 400) problems.push(`HTTP ${r.status()}: ${r.url()}`); });
const keep = new Set(['demo-clash']); // README screenshots; the rest only when OUT_ALL=1
const shot = async (name) => { if (out && (keep.has(name) || process.env.OUT_ALL)) await page.screenshot({ path: `${out}/${name}.png`, fullPage: true }); };
const heading = (name) => page.getByRole('heading', { level: 1, name });

async function signIn(user) {
  await page.getByLabel('User name').fill(user);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

async function signOut() {
  await page.getByRole('button', { name: 'Sign out' }).click();
  await heading('Staff sign-in').waitFor();
}

try {
  // A fresh device: start from the seed.
  await page.goto(`${base}/`);
  await heading('Staff sign-in').waitFor({ timeout: 60000 });
  await page.getByRole('button', { name: 'Reset demo' }).click();
  await heading('Staff sign-in').waitFor();
  await expect(page.getByText('Browser-only demo.').isVisible(), 'banner says browser-only demo');
  await expect(page.getByText('data stays on this device').isVisible(), 'banner says data stays on this device');
  await shot('demo-sign-in');

  await page.getByLabel('User name').fill('admin');
  await page.getByLabel('Password').fill('wrong-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('Wrong user name or password.').isVisible(), 'wrong password refused');

  await signIn('admin');
  await heading('Timetable').waitFor();
  log('admin signed in, timetable shown');
  await page.goto(`${base}/?day=Monday`);
  await page.getByRole('link', { name: /Form 4 Add Maths\b.*16:00/ }).first().waitFor();
  await shot('demo-timetable');

  // Clash check: Teacher Aina already teaches Form 4 Add Maths in Room B on Mondays 16:00-17:30.
  await page.getByRole('link', { name: 'New class', exact: true }).click();
  await heading('New class').waitFor();
  await page.getByLabel('Class name').fill('Form 4 Add Maths (extra)');
  await page.getByLabel('Level').fill('Form 4');
  await page.getByLabel('Subject').selectOption({ label: 'Additional Mathematics' });
  await page.getByLabel('Teacher').selectOption({ label: 'Teacher Aina (demo)' });
  await page.getByRole('combobox', { name: /^Room/ }).selectOption({ label: 'Room B (12 seats)' });
  await page.getByRole('spinbutton', { name: 'Seats' }).fill('10');
  await page.getByRole('spinbutton', { name: 'Seats' }).dispatchEvent('change');
  await page.getByLabel('Day').selectOption('Monday');
  await page.getByLabel('Starts').fill('16:30');
  await page.getByLabel('Ends').fill('17:30');
  await page.getByText(/Double-booked with 1 class/).waitFor();
  await expect(page.getByText('same teacher: Teacher Aina (demo)').isVisible(), 'clash lists same teacher');
  await expect(page.getByText('same room: Room B').isVisible(), 'clash lists same room');
  await expect(page.getByRole('button', { name: 'Save class' }).isDisabled(), 'save refused while it clashes');
  await shot('demo-clash');
  await page.getByLabel('Starts').fill('19:30');
  await page.getByLabel('Ends').fill('20:30');
  await page.getByText('Fits. No teacher or room is double-booked.').waitFor();
  await page.getByRole('button', { name: 'Save class' }).click();
  await page.getByText(/Saved Form 4 Add Maths \(extra\)/).waitFor();
  log('clash-free class saved and shown on the timetable');

  // Enrolment and waiting list: Form 1 Bahasa Melayu is full (7 enrolled + Haziq's offer), 3 waiting.
  await page.goto(`${base}/?day=Thursday`);
  await page.getByRole('link', { name: /Form 1 Bahasa Melayu/ }).click();
  await page.getByRole('link', { name: /Roster/ }).click();
  await heading('Form 1 Bahasa Melayu').waitFor();
  await page.getByLabel('Student').selectOption({ label: 'Alya (demo) (Form 4)' });
  await page.getByRole('button', { name: 'Add to waiting list' }).click();
  await page.getByText('Alya (demo) joined the waiting list.').waitFor();
  await expect(page.getByRole('heading', { name: /Waiting list\s*4/ }).isVisible(), 'full class: new student joins the waiting list (4th)');
  await page.locator('li.offer', { hasText: 'Haziq (demo)' }).getByRole('button', { name: 'Accept' }).click();
  await page.getByText(/Haziq \(demo\) accepted the seat/).waitFor();
  log('offer accepted');
  await page.locator('li', { hasText: 'Aiman (demo)' }).getByRole('button', { name: 'Withdraw' }).click();
  await page.locator('li.offer', { hasText: 'Ivy (demo)' }).waitFor();
  log('withdrawal frees a seat; it is offered to the first student waiting (Ivy)');
  await shot('demo-roster');

  // Students and guardians.
  await page.getByRole('link', { name: 'Students', exact: true }).click();
  await heading('Students & guardians').waitFor();
  await page.getByLabel('Student name').fill('Siti (demo)');
  await page.getByLabel('School year').fill('Form 2');
  await page.getByLabel("New guardian's name").fill('Guardian 11 (demo)');
  await page.getByRole('button', { name: 'Add student' }).click();
  await page.getByText('Added Siti (demo).').waitFor();
  log('student with a new guardian added');

  // Correct a student, mark as left (refused while a make-up booking is coming), bring back.
  const editCard = page.locator('#student-edit-card');
  await page.getByRole('button', { name: 'Edit Siti (demo)', exact: true }).click();
  await editCard.getByRole('heading', { name: 'Edit Siti (demo)' }).waitFor();
  await expect(page.evaluate(() => document.activeElement?.id === 'edit-name'), 'edit: focus on the name field');
  await editCard.locator('#edit-name').fill('Siti Aisyah (demo)');
  await editCard.locator('#edit-level').fill('Form 3');
  await editCard.getByRole('button', { name: 'Save changes' }).click();
  await page.getByText('Saved: Siti Aisyah (demo), Form 3, guardian Guardian 11 (demo).').waitFor();
  await expect(page.locator('tr', { hasText: 'Siti Aisyah (demo)' }).getByText('Form 3').isVisible(), 'edit: name and school year corrected in the list');
  await page.getByRole('button', { name: 'Edit Owen (demo)', exact: true }).click();
  await editCard.getByRole('button', { name: 'Mark as left' }).click();
  await expect(page.evaluate(() => document.activeElement?.id === 'leave-yes'), 'mark as left asks first; focus on the yes button');
  await editCard.getByRole('button', { name: 'Yes, Owen (demo) has left' }).click();
  await page.getByText(/Owen \(demo\) still has coming make-up bookings: Form 4 Add Maths \(weekend\)/).waitFor();
  await expect(page.locator('tr', { hasText: 'Owen (demo)' }).count().then((n) => n === 1), 'mark as left refused while a make-up booking is coming');
  await editCard.getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('button', { name: 'Edit Siti Aisyah (demo)', exact: true }).click();
  await editCard.getByRole('button', { name: 'Mark as left' }).click();
  await editCard.getByRole('button', { name: 'Yes, Siti Aisyah (demo) has left' }).click();
  await page.getByText('Siti Aisyah (demo) has left. Places ended: none.').waitFor();
  const leftList = page.locator('section.leftlist');
  await expect(leftList.getByText('Siti Aisyah (demo)').isVisible().then(async (v) => v && (await page.locator('tr', { hasText: 'Siti Aisyah (demo)' }).count()) === 0), 'left: moved from the list to "Students who left"');
  await leftList.getByRole('button', { name: 'Bring back Siti Aisyah (demo)' }).click();
  await page.getByText(/Siti Aisyah \(demo\) is back on the list/).waitFor();
  await expect(page.locator('section.leftlist').count().then(async (n) => n === 0 && (await page.locator('tr', { hasText: 'Siti Aisyah (demo)' }).count()) === 1), 'brought back onto the list');

  // Parent one-time codes: made on the Students page (shown once, only a hash saved), used once on /parent.
  const codeCard = page.locator('#parent-code-card');
  const issueFor = async (name) => {
    await page.getByRole('button', { name: `Parent code for ${name}`, exact: true }).click();
    await codeCard.getByRole('heading', { name: `Parent code for ${name}` }).waitFor();
    return (await codeCard.locator('.parentcode code').innerText()).trim();
  };
  const owenCode = await issueFor('Owen (demo)');
  await expect(/^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$/.test(owenCode), 'parent code shown in groups of four');
  await expect(page.evaluate(() => document.activeElement?.id === 'parent-code-card'), 'focus moves to the code card');
  await expect(page.evaluate((c) => !localStorage.getItem('tuisyen-demo-v1').includes(c.replaceAll('-', '').slice(5)), owenCode), 'only a hash of the code is saved');
  await expect(codeCard.getByText('It works once, until').isVisible(), 'card says the code works once, until when');
  await codeCard.getByRole('button', { name: 'Done' }).click();
  await expect(codeCard.count().then((n) => n === 0), 'Done closes the card; the code is not shown again');
  await expect(page.evaluate(() => document.activeElement?.getAttribute('aria-label') === 'Parent code for Owen (demo)'), 'focus back on the button that made it');
  const marcusCode = await issueFor('Marcus (demo)');
  await codeCard.getByRole('button', { name: 'Cancel this code' }).click();
  await page.getByText('The parent code for Marcus (demo) is cancelled.').waitFor();
  log('a parent code can be cancelled');
  const oldAlya = await issueFor('Alya (demo)');
  await codeCard.getByRole('button', { name: 'Done' }).click();
  const alyaCode = await issueFor('Alya (demo)');
  await codeCard.getByRole('link', { name: 'Parent view' }).click();
  await heading('Parent view').waitFor();
  const codeBox = page.getByLabel('Code', { exact: true });
  const showWith = async (typed) => { await codeBox.fill(typed); await page.getByRole('button', { name: 'Show', exact: true }).click(); };
  await showWith('ABCD-EFGH-JKMN-PQRS');
  await page.getByText('This code is not valid.').waitFor();
  await expect(codeBox.getAttribute('aria-invalid').then((v) => v === 'true'), 'wrong code refused, field marked invalid');
  await expect(codeBox.inputValue().then((v) => v === ''), 'typed code not echoed back');
  await showWith(marcusCode);
  await page.getByText('This code is not valid.').waitFor();
  log('cancelled code refused');
  await showWith(oldAlya);
  await page.getByText('This code is not valid.').waitFor();
  log('an older code is ended by the newer one');
  await showWith(alyaCode);
  await page.getByRole('heading', { level: 2, name: /Alya \(demo\)/ }).waitFor();
  await page.getByRole('button', { name: 'Enter another code' }).click();
  await showWith(owenCode.toLowerCase().replaceAll('-', ' '));
  await page.getByRole('heading', { level: 2, name: /Owen \(demo\)/ }).waitFor();
  await expect(page.getByText('This code is now used.').isVisible(), 'lower case + spaces accepted; summary says the code is now used');
  await expect(page.locator('.parentlist li', { hasText: 'Form 4 Add Maths (weekend)' }).first().getByText('make-up class').isVisible(), 'coming booked make-up listed with its badge');
  await expect(page.getByText(/Missed Form 4 Add Maths on .*: make-up class booked in Form 4 Add Maths \(weekend\)/).isVisible(), 'booked make-up explained');
  await expect(page.locator('.parentlist li', { hasText: 'Absent' }).count().then((n) => n === 1), 'recent attendance shows the absence');
  await expect(page.getByText('Marcus (demo)').count().then((n) => n === 0), "no other child's data");
  await shot('demo-parent-view');
  await page.getByRole('button', { name: 'Enter another code' }).click();
  await showWith(owenCode);
  await page.getByText('This code is not valid.').waitFor();
  log('a used code is refused the second time');
  await signOut();
  await page.goto(`${base}/parent`);
  await heading('Parent view').waitFor();
  await expect(page.url().endsWith('/parent'), 'parent page opens without signing in');
  await page.goto(`${base}/login`);
  await heading('Staff sign-in').waitFor();

  // Teacher: own classes only, takes attendance, no front-desk pages.
  await signIn('aina');
  await heading('My timetable').waitFor();
  await page.goto(`${base}/?day=Monday`);
  await expect(page.getByRole('link', { name: /Form 4 Physics/ }).count().then((n) => n === 0), "teacher does not see another teacher's class");
  await page.getByRole('link', { name: /Form 4 Add Maths\b.*16:00/ }).first().click();
  await heading('Attendance: Form 4 Add Maths').waitFor();
  const alya = page.locator('li.markrow', { hasText: 'Alya (demo)' });
  await alya.getByRole('button', { name: 'Absent' }).click();
  await alya.getByText(/Make-up credit until/).waitFor();
  await expect(alya.getByRole('button', { name: 'Book make-up' }).count().then((n) => n === 0), 'teacher marks absent; credit earned; no booking for teachers');
  await shot('demo-teacher-attendance');
  await page.goto(`${base}/students`);
  await heading('Front desk only').waitFor();
  log('teacher kept out of the students page');
  await signOut();

  // Front desk books Marcus's open make-up credit.
  await signIn('admin');
  await heading('Timetable').waitFor();
  await page.getByRole('link', { name: 'Make-ups' }).click();
  await heading('Make-up credits').waitFor();
  const marcus = page.locator('li.markrow', { hasText: 'Marcus (demo)' });
  await marcus.getByRole('button', { name: 'Book make-up' }).click();
  await marcus.locator('.optionlist li').first().waitFor();
  await marcus.locator('.optionlist li').first().getByRole('button', { name: 'Book' }).click();
  await marcus.getByText(/Make-up booked: Form 4 Add Maths/).waitFor();
  log('make-up booked into a same-course session with a free seat');
  await shot('demo-makeup');

  // Admin screens: teachers and rooms (retire refused while classes meet, seat floor), staff accounts.
  await page.getByRole('link', { name: 'Teachers & rooms' }).click();
  await heading('Teachers and rooms').waitFor();
  const teacherRow = (name) => page.locator('section[aria-labelledby="teachers-h"] li', { hasText: name });
  const roomRow = (name) => page.locator('section[aria-labelledby="rooms-h"] li', { hasText: name });
  await teacherRow('Teacher Ezra (demo)').getByRole('button', { name: 'Retire' }).click();
  await page.getByText('Teacher Ezra (demo) still teaches 2 classes. Give them another teacher or end them first.').waitFor();
  await expect(page.locator('ul.blocking').getByRole('link', { name: 'Form 1 Bahasa Melayu' }).isVisible(), 'retire refused while classes still meet; blocking classes linked');
  await expect(teacherRow('Teacher Ezra (demo)').getByRole('button', { name: 'Retire' }).isVisible(), 'refused teacher stays active');
  await shot('demo-manage-refused');

  await roomRow('Room C').getByRole('button', { name: 'Edit' }).click();
  const editRoom = page.locator('section[aria-labelledby="rooms-h"] form.inlineedit');
  await expect(editRoom.getByText('At least 8 seats: the largest class that still meets here.').isVisible(), 'room edit shows the seat floor');
  await editRoom.getByLabel('Seats').fill('6');
  await editRoom.getByRole('button', { name: 'Save' }).click();
  await editRoom.getByText('Form 1 Bahasa Melayu still meets here with 8 seats; keep at least 8 or lower that class first.').waitFor();
  log('seat cut below a class that still meets refused');
  await editRoom.getByLabel('Seats').fill('10');
  await editRoom.getByRole('button', { name: 'Save' }).click();
  await page.getByText('Saved Room C (10 seats).').waitFor();
  log('room seats raised');

  await page.getByLabel('New teacher').fill('Teacher Farah (demo)');
  await page.getByRole('button', { name: 'Add teacher' }).click();
  await page.getByText('Added Teacher Farah (demo).').waitFor();
  await teacherRow('Teacher Farah (demo)').getByRole('button', { name: 'Retire' }).click();
  await page.getByText('Teacher Farah (demo) is retired and no longer offered for classes.').waitFor();
  await expect(teacherRow('Teacher Farah (demo)').locator('.badge', { hasText: 'Retired' }).isVisible(), 'teacher without classes retired (badge)');
  await teacherRow('Teacher Farah (demo)').getByRole('button', { name: 'Bring back' }).click();
  await page.getByText('Teacher Farah (demo) is back and can be given classes again.').waitFor();
  log('retired teacher brought back');

  await page.getByLabel('New room').fill('Room D');
  await page.locator('form.addrow').getByLabel('Seats').fill('10');
  await page.getByRole('button', { name: 'Add room' }).click();
  await page.getByText('Added Room D (10 seats).').waitFor();
  await roomRow('Room D').getByRole('button', { name: 'Retire' }).click();
  await page.getByText('Room D is retired and no longer offered for classes.').waitFor();
  await page.getByRole('link', { name: 'New class', exact: true }).click();
  await heading('New class').waitFor();
  const roomOptions = await page.getByRole('combobox', { name: /^Room/ }).locator('option').allTextContents();
  await expect(!roomOptions.some((o) => o.startsWith('Room D')) && roomOptions.some((o) => o.startsWith('Room C (10 seats)')), 'retired room left the class form; edited seats shown');

  await page.getByRole('link', { name: 'Staff', exact: true }).click();
  await heading('Staff accounts').waitFor();
  const accountRow = (name) => page.locator('section[aria-labelledby="accounts-h"] li', { hasText: name });
  const own = accountRow('(you)');
  await expect(own.getByRole('button', { name: 'Reset password' }).isVisible().then(async (v) => v && (await own.getByRole('button', { name: 'Turn off' }).count()) === 0), 'own row: reset password, no turn off');
  await page.getByRole('button', { name: 'Add sign-in' }).click();
  await page.getByText('Pick a teacher from the list.').waitFor();
  await expect(page.getByText('Use at least 10 characters.').isVisible(), 'empty sign-in form: every field problem shown at once');
  await page.locator('aside select').selectOption({ label: 'Teacher Chandra (demo)' });
  await expect(page.getByLabel('Name staff see').inputValue().then((v) => v === 'Teacher Chandra (demo)'), 'display name suggested from the teacher');
  await page.getByLabel('User name').fill('chandra');
  await page.getByLabel('First password').fill('chandra-demo-only');
  await page.getByRole('button', { name: 'Add sign-in' }).click();
  await page.getByText('Added sign-in chandra for Teacher Chandra (demo).').waitFor();
  log('teacher sign-in added');
  await accountRow('boon').getByRole('button', { name: 'Turn off' }).click();
  await page.getByRole('button', { name: 'Yes, turn off boon' }).click();
  await page.getByText('boon is turned off and can no longer sign in.').waitFor();
  await expect(accountRow('boon').locator('.badge', { hasText: 'Turned off' }).isVisible(), 'account turned off (badge)');
  await shot('demo-staff');
  await signOut();
  await signIn('boon');
  await expect(page.getByText('Wrong user name or password.').isVisible(), 'turned-off account cannot sign in');
  await signIn('chandra');
  await heading('My timetable').waitFor();
  log('new teacher sign-in works (demo password)');
  for (const path of ['/manage', '/staff']) {
    await page.goto(`${base}${path}`);
    await heading('Front desk only').waitFor();
  }
  log('teacher kept out of the admin screens');
  await signOut();
  await signIn('admin');
  await heading('Timetable').waitFor();
  await page.getByRole('link', { name: 'Staff', exact: true }).click();
  await accountRow('boon').getByRole('button', { name: 'Turn on' }).click();
  await page.getByText('boon is turned on again.').waitFor();
  await own.getByRole('button', { name: 'Reset password' }).click();
  await own.getByLabel(/New password for admin/).fill('short');
  await own.getByRole('button', { name: 'Set password' }).click();
  await own.getByText('Use at least 10 characters.').waitFor();
  await own.getByLabel(/New password for admin/).fill('admin-new-password');
  await own.getByRole('button', { name: 'Set password' }).click();
  await page.getByText(/Password changed: sign in again/).waitFor();
  log('own password reset signs you out');
  await signIn('admin');
  await heading('Timetable').waitFor();

  // Term roll-over: continue Form 4 Add Maths into the next term (same rules as the server; nothing leaves the browser).
  await page.goto(`${base}/?day=Monday`);
  await page.getByRole('link', { name: /Form 4 Add Maths\b.*16:00/ }).first().click();
  await page.getByRole('link', { name: 'Next term', exact: true }).click();
  await heading('Continue into the next term').waitFor();
  const oldClassPath = new URL(page.url()).pathname; // /classes/{id}/next-term
  await expect(page.locator('.checkpanel').getByText(/Comes along: \d+ enrolled, \d+ waiting/).isVisible(), 'next term: preview counts the students that come along');
  const suggested = await page.locator('#next-starts').inputValue();
  const todayMy = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kuala_Lumpur' });
  await expect(suggested > todayMy, 'next term: suggested first date is after today');
  await page.locator('#next-starts').fill(todayMy);
  await page.locator('#next-starts').blur();
  await page.locator('#next-dates-error').getByText(/The new term must start on/).waitFor();
  await expect(page.getByRole('button', { name: 'Continue class' }).isDisabled(), 'next term: today is refused on the field and the button waits');
  await page.locator('#next-starts').fill(suggested);
  await page.locator('#next-starts').blur();
  await page.locator('#next-dates-error').waitFor({ state: 'detached' });
  await page.getByRole('button', { name: 'Continue class' }).click();
  await heading('Form 4 Add Maths').waitFor();
  await expect(/\/classes\/\d+\/roster$/.test(new URL(page.url()).pathname) && !page.url().includes(oldClassPath.split('/')[2] + '/'), 'next term: continuing opens the new class roster');
  await expect(page.getByRole('heading', { name: /Enrolled\s*5/ }).isVisible(), 'next term: the 5 enrolled students keep their seats');
  await page.goto(`${base}${oldClassPath}`);
  await page.getByText('This class was already continued into a new term.').waitFor();
  await expect(page.locator('#next-starts').count().then((n) => n === 0), 'next term: a class is continued only once (link to the new one instead)');
  await shot('demo-next-term');

  // Reset puts the seed back.
  await page.getByRole('button', { name: 'Reset demo' }).click();
  await page.getByText(/Demo reset/).waitFor();
  await page.getByRole('link', { name: 'Make-ups' }).click();
  await marcus.getByRole('button', { name: 'Book make-up' }).waitFor();
  await expect(page.locator('li.markrow', { hasText: 'Alya (demo)' }).count().then((n) => n === 0), 'reset: seed back (Marcus open again, Alya has no credit)');

  // Phone width: banner, sign-in and attendance fit without sideways scrolling.
  const phone = await browser.newPage({ viewport: { width: 390, height: 844 } });
  phone.on('console', (m) => { if (m.type() === 'error') problems.push(`phone console: ${m.text()}`); });
  await phone.goto(`${base}/login`);
  await phone.getByLabel('User name').fill('aina');
  await phone.getByLabel('Password').fill(password);
  await phone.getByRole('button', { name: 'Sign in' }).click();
  await phone.getByRole('heading', { level: 1, name: 'My timetable' }).waitFor();
  await phone.goto(`${base}/?day=Monday`);
  await phone.getByRole('link', { name: /Form 4 Add Maths\b.*16:00/ }).first().click();
  await phone.getByRole('heading', { level: 1, name: 'Attendance: Form 4 Add Maths' }).waitFor();
  const overflow = await phone.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  if (out) await phone.screenshot({ path: `${out}/demo-attendance-phone.png`, fullPage: true });
  await expect(overflow <= 0, `phone 390 px: no sideways scroll (overflow ${overflow} px)`);

  // Phone width: the admin screens fit and every nav link stays on screen.
  const phoneAdmin = await browser.newPage({ viewport: { width: 390, height: 844 } });
  phoneAdmin.on('console', (m) => { if (m.type() === 'error') problems.push(`phone admin console: ${m.text()}`); });
  await phoneAdmin.goto(`${base}/login`);
  await phoneAdmin.getByLabel('User name').fill('admin');
  await phoneAdmin.getByLabel('Password').fill(password);
  await phoneAdmin.getByRole('button', { name: 'Sign in' }).click();
  await phoneAdmin.getByRole('heading', { level: 1, name: 'Timetable' }).waitFor();
  for (const [path, title] of [['/manage', 'Teachers and rooms'], ['/staff', 'Staff accounts']]) {
    await phoneAdmin.goto(`${base}${path}`);
    await phoneAdmin.getByRole('heading', { level: 1, name: title }).waitFor();
    const over = await phoneAdmin.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    const offscreen = await phoneAdmin.evaluate(() => [...document.querySelectorAll('.topbar nav a')]
      .filter((a) => { const r = a.getBoundingClientRect(); return r.left < 0 || r.right > window.innerWidth; }).length);
    await expect(over <= 0 && offscreen === 0, `phone 390 px ${path}: no sideways scroll (overflow ${over} px), nav links on screen`);
  }
  // ---------- Languages: EN / BM / 中文 switcher (stored in localStorage, no server) ----------
  // Each language: switch on the sign-in page, sign in, open every translated page at 1280 and 390 px. Checks: the
  // page language, no English UI words left, no sideways scroll, header controls on screen, an action answered in
  // that language, and the demo centre's saved data untouched by switching.
  const english = /\b(Week of|This week|Previous|Next|seats?|classes|Waiting list|Enrolled|Offers|present|absent|late|not marked|Make-up|Search|Guardian|Add student|Timetable|Sign out|Reset demo|Browser-only|Staff sign-in|User name|Password|Attendance|Roster|credits?|Teachers|Rooms|Retire|Rename|Bring back|Add teacher|Add room|New class|Edit class|Save|Cancel|Accounts|Reset password|Turn off|Turn on|Subject|Level|Starts|Ends|First date|Fits|still teaches|Pick a teacher|Give a name|Front desk|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)\b/;
  const langs = [
    { code: 'ms', button: 'BM', signIn: 'Log masuk kakitangan', timetable: 'Jadual waktu', students: 'Pelajar & penjaga', credits: 'Kredit kelas ganti', manage: 'Guru dan bilik', staff: 'Akaun kakitangan', newClass: 'Kelas baharu', present: 'Hadir', joined: /telah menyertai senarai menunggu/, wrong: 'Nama pengguna atau kata laluan salah.', day: 'Isn', parent: 'Paparan ibu bapa', notValid: 'Kod ini tidak sah.' },
    { code: 'zh-Hans', button: '中文', signIn: '员工登录', timetable: '课表', students: '学生与监护人', credits: '补课额度', manage: '老师与教室', staff: '员工账号', newClass: '新增班级', present: '出席', joined: /已加入候补名单/, wrong: '用户名或密码错误。', day: '周一', parent: '家长查看', notValid: '此代码无效' },
  ];
  const watch = (p, label) => {
    p.on('console', (m) => { if (m.type() === 'error') problems.push(`${label} console: ${m.text()}`); });
    p.on('pageerror', (e) => problems.push(`${label} pageerror: ${e.message}`));
    p.on('response', (r) => { if (r.status() >= 400) problems.push(`${label} HTTP ${r.status()}: ${r.url()}`); });
  };
  const fits = async (p, what) => {
    const over = await p.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    const offscreen = await p.evaluate(() => [...document.querySelectorAll('.topbar a, .topbar button')]
      .filter((a) => { const r = a.getBoundingClientRect(); return r.width > 0 && (r.left < 0 || r.right > window.innerWidth); }).length);
    await expect(over <= 0 && offscreen === 0, `${what}: no sideways scroll (overflow ${over} px), header controls on screen`);
  };
  const noEnglish = async (p, what) => {
    const text = (await p.locator('body').innerText()).replace(/\(demo\)|Front desk \(demo\)|Teacher \w+|Guardian \d+|Room [A-Z]|Science Lab|Form \d[^\n·,]*/g, '');
    const left = text.match(english);
    await expect(!left, `${what}: no English UI words left${left ? ` (found "${left[0]}")` : ''}`);
  };
  for (const lang of langs) {
    const ctx = await browser.newContext({ locale: 'en-US', viewport: { width: 1280, height: 900 } });
    const p = await ctx.newPage();
    watch(p, lang.code);
    await p.goto(`${base}/login`);
    await p.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor({ timeout: 60000 });
    const before = await p.evaluate(() => localStorage.getItem('tuisyen-demo-v1'));
    await p.getByRole('button', { name: lang.button, exact: true }).click();
    await p.getByRole('heading', { level: 1, name: lang.signIn }).waitFor();
    await expect(p.evaluate(() => [document.documentElement.lang, localStorage.getItem('tuisyen-demo-lang')]).then(([a, b]) => a === lang.code && b === lang.code), `${lang.code}: switcher stores the choice, <html lang> follows`);
    await expect(p.evaluate(() => localStorage.getItem('tuisyen-demo-v1')).then((after) => after === before && before !== null), `${lang.code}: switching keeps the demo centre's saved data`);
    await expect(p.getByRole('button', { name: lang.button, exact: true }).getAttribute('aria-current').then((v) => v === 'true'), `${lang.code}: active language marked`);
    await noEnglish(p, `${lang.code} sign-in`);
    await p.locator('input[name=username]').fill('admin');
    await p.locator('input[name=password]').fill('wrong-password');
    await p.locator('form button[type=submit]').click();
    await p.getByText(lang.wrong).waitFor();
    await p.locator('input[name=password]').fill(password);
    await p.locator('form button[type=submit]').click();
    await p.getByRole('heading', { level: 1, name: lang.timetable }).waitFor();
    await p.goto(`${base}/?day=Monday`);
    await p.locator('.daytabs .dname', { hasText: lang.day }).first().waitFor();
    await noEnglish(p, `${lang.code} timetable`);
    const classLink = await p.locator('a.block', { hasText: 'Form 4 Add Maths' }).first().getAttribute('href');
    const pages = [
      ['/students', lang.students],
      ['/credits', lang.credits],
      ['/?day=Monday', lang.timetable],
      ['/classes/9999/roster', null],
      [`${classLink}/roster`, null],
      [`${classLink}/attendance`, null],
      [classLink, null],
      ['/classes/new?day=Monday', lang.newClass],
      ['/manage', lang.manage],
      ['/staff', lang.staff],
      ['/parent', lang.parent],
    ];
    for (const [path, title] of pages) {
      await p.goto(`${base}${path}`);
      await (title ? p.getByRole('heading', { level: 1, name: title }) : p.locator('h1')).first().waitFor();
      await p.locator('main').waitFor();
      await noEnglish(p, `${lang.code} ${path}`);
      await fits(p, `${lang.code} ${path} 1280 px`);
    }

    // The longer BM / 中文 header (6 links + switcher + sign-out) at tablet and small laptop widths.
    for (const w of [1024, 768]) {
      await p.setViewportSize({ width: w, height: 900 });
      await p.goto(`${base}/?day=Monday`);
      await p.locator('.daytabs').waitFor();
      await fits(p, `${lang.code} timetable ${w} px`);
    }
    await p.setViewportSize({ width: 1280, height: 900 });

    // Actions answer in this language: a full class's waiting list, an absence that earns a credit.
    await p.goto(`${base}/?day=Thursday`);
    const full = await p.locator('a.block', { hasText: 'Form 1 Bahasa Melayu' }).getAttribute('href');
    await p.goto(`${base}${full}/roster`);
    const pick = p.locator('aside select');
    const option = (await pick.locator('option').nth(1).getAttribute('value'));
    await pick.selectOption(option);
    await p.locator('aside button[type=submit]').click();
    await p.getByText(lang.joined).waitFor();
    log(`${lang.code}: joining a full class answered in this language`);
    await p.goto(`${base}${classLink}/attendance`);
    const row = p.locator('li.markrow').first();
    await row.locator('button.markbtn.absent').click();
    await row.locator('.creditline').waitFor();
    await noEnglish(p, `${lang.code} attendance after marking absent`);
    await p.locator('.creditline button').first().click();
    await p.locator('.choices').waitFor();
    await noEnglish(p, `${lang.code} make-up choices`);
    await p.goto(`${base}/not-found`);
    await noEnglish(p, `${lang.code} not-found page`);

    // Admin screens answer in this language: a refused retire (names the classes), empty add forms, a clash.
    await p.goto(`${base}/manage`);
    await p.getByRole('heading', { level: 1, name: lang.manage }).waitFor();
    await p.locator('li', { hasText: 'Teacher Ezra (demo)' }).locator('.rowactions button').nth(1).click();
    await p.locator('.notice.bad .blocking li').first().waitFor();
    await noEnglish(p, `${lang.code} manage: refused retire`);
    await p.locator('form.addrow').nth(1).locator('input[type=number]').fill('12'); // empty name: refused by the demo's rule (min=1 would stop a 0 in the browser)
    await p.locator('form.addrow').nth(1).locator('button[type=submit]').click();
    await p.locator('form.addrow').nth(1).locator('.fielderror').first().waitFor();
    await noEnglish(p, `${lang.code} manage: empty room form`);
    await fits(p, `${lang.code} manage after messages 1280 px`);
    await p.goto(`${base}/staff`);
    await p.getByRole('heading', { level: 1, name: lang.staff }).waitFor();
    await p.locator('aside button[type=submit]').click();
    await noEnglish(p, `${lang.code} staff: empty sign-in form`);
    await p.locator('.rowactions button').first().click();
    await noEnglish(p, `${lang.code} staff: reset password form`);
    await p.goto(`${base}/classes/new?day=Monday`);
    await p.getByRole('heading', { level: 1, name: lang.newClass }).waitFor();
    const formSelects = p.locator('form.form select');
    await formSelects.nth(1).selectOption({ label: 'Teacher Aina (demo)' });
    await p.locator('input[type=time]').first().fill('16:00');
    await p.locator('input[type=time]').nth(1).fill('15:00');
    await p.locator('input[type=time]').nth(1).dispatchEvent('change');
    await noEnglish(p, `${lang.code} class form with problems`);
    log(`${lang.code}: manage / staff / class form messages in this language`);

    // Parent code in this language: the card, a refused code, and the child's summary.
    await p.goto(`${base}/students`);
    await p.getByRole('heading', { level: 1, name: lang.students }).waitFor();
    // First the edit card and a refused "mark as left" (Owen's make-up booking is still to come).
    await p.locator('tr', { hasText: 'Owen (demo)' }).locator('button[id^=edit-btn-]').click();
    await p.locator('#leave-ask').click();
    await p.locator('#leave-yes').click();
    await p.locator('#page-notice.bad').waitFor();
    await noEnglish(p, `${lang.code} students: edit card and a refused mark as left`);
    await p.locator('#student-edit-card button.ghost[type=button]').first().click();
    await p.locator('tr', { hasText: 'Owen (demo)' }).locator('button[id^=code-btn-]').click();
    const card = p.locator('#parent-code-card');
    await card.waitFor();
    await noEnglish(p, `${lang.code} students: parent code card`);
    const code = (await card.locator('.parentcode code').innerText()).trim();
    await card.locator('a[href="/parent"]').click();
    await p.getByRole('heading', { level: 1, name: lang.parent }).waitFor();
    await p.locator('#parent-code').fill('0000-0000-0000-0000');
    await p.locator('form button[type=submit]').click();
    await p.getByText(lang.notValid).waitFor();
    await noEnglish(p, `${lang.code} parent: refused code`);
    await p.locator('#parent-code').fill(code);
    await p.locator('form button[type=submit]').click();
    await p.locator('h2.childname').waitFor();
    await noEnglish(p, `${lang.code} parent: child's summary`);
    await fits(p, `${lang.code} parent summary 1280 px`);
    await p.setViewportSize({ width: 390, height: 844 });
    await fits(p, `${lang.code} parent summary 390 px`);
    await p.setViewportSize({ width: 1280, height: 900 });
    log(`${lang.code}: parent code card and parent view in this language`);

    // Phone width in this language, signed in as a teacher too.
    const phone8 = await ctx.newPage(); // a new tab: same stored language, signs in again (sessionStorage)
    await phone8.setViewportSize({ width: 390, height: 844 });
    watch(phone8, `${lang.code} phone`);
    await phone8.goto(`${base}/login`);
    await phone8.getByRole('heading', { level: 1, name: lang.signIn }).waitFor({ timeout: 60000 });
    await fits(phone8, `${lang.code} sign-in 390 px`);
    await phone8.locator('input[name=username]').fill('admin');
    await phone8.locator('input[name=password]').fill(password);
    await phone8.locator('form button[type=submit]').click();
    await phone8.locator('.daytabs').waitFor();
    for (const [path] of pages) {
      await phone8.goto(`${base}${path}`);
      await phone8.locator('h1').first().waitFor({ timeout: 60000 });
      await fits(phone8, `${lang.code} ${path} 390 px`);
    }
    await phone8.locator('.signout button').click();
    await phone8.locator('input[name=username]').fill('aina');
    await phone8.locator('input[name=password]').fill(password);
    await phone8.locator('form button[type=submit]').click();
    await phone8.locator('.daytabs').waitFor();
    await noEnglish(phone8, `${lang.code} teacher timetable`);
    await fits(phone8, `${lang.code} teacher timetable 390 px`);
    await phone8.goto(`${base}/students`);
    await phone8.locator('h1').waitFor();
    await noEnglish(phone8, `${lang.code} teacher kept out of students`);
    await ctx.close();
  }

  // Browser language when nothing is stored: zh-CN / zh-MY -> 中文, ms-MY -> BM, zh-TW -> English; a stored choice wins.
  for (const [locale, h1] of [['zh-CN', '员工登录'], ['zh-MY', '员工登录'], ['ms-MY', 'Log masuk kakitangan'], ['zh-TW', 'Staff sign-in'], ['fr-FR', 'Staff sign-in']]) {
    const ctx = await browser.newContext({ locale });
    const p = await ctx.newPage();
    watch(p, locale);
    await p.goto(`${base}/login`);
    await p.getByRole('heading', { level: 1, name: h1 }).waitFor({ timeout: 60000 });
    if (locale === 'zh-CN') {
      await p.getByRole('button', { name: 'EN', exact: true }).click();
      await p.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor();
      await p.reload();
      await p.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor({ timeout: 60000 });
    }
    log(`browser ${locale}: starts in the right language${locale === 'zh-CN' ? '; stored EN wins after reload' : ''}`);
    await ctx.close();
  }

  // A tampered stored value is ignored (English), and the switcher stays usable.
  {
    const ctx = await browser.newContext({ locale: 'en-US' });
    await ctx.addInitScript(() => { if (!sessionStorage.getItem('t')) { sessionStorage.setItem('t', '1'); localStorage.setItem('tuisyen-demo-lang', '<img src=x>'); } });
    const p = await ctx.newPage();
    watch(p, 'tampered');
    await p.goto(`${base}/login`);
    await p.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor({ timeout: 60000 });
    await expect(p.evaluate(() => document.documentElement.lang).then((l) => l === 'en'), 'unknown stored language ignored (English)');
    await ctx.close();
  }
} catch (e) {
  problems.push(String(e.message ?? e));
  await page.screenshot({ path: '/tmp/tuisyen-demo-check-failure.png', fullPage: true }).catch(() => {});
} finally {
  await browser.close();
}

if (problems.length) {
  console.error(problems.join('\n'));
  process.exit(1);
}
console.log('demo check passed: 0 console errors');
