// A wrong form field, as a screen reader gets it (I20-9b): its accessible name is its label and nothing else, it is
// marked invalid, and its accessible description is the message. In all three languages, and the marks go away
// again once the field is right.
import { test, expect } from '@playwright/test';
import { asAdmin, expectAccessible, open } from './support.mjs';

test.use(asAdmin);

/** Expects a field to be named by `name`, marked invalid and described by `description` (string or RegExp). */
async function expectWrong(field, name, description) {
  await expect(field).toHaveAttribute('aria-invalid', 'true');
  await expect(field).toHaveAccessibleName(name);
  await expect(field).toHaveAccessibleDescription(description);
}

/** Expects a field to be named by `name` and carry no error marks. */
async function expectFine(field, name) {
  await expect(field).not.toHaveAttribute('aria-invalid', /.*/);
  await expect(field).not.toHaveAttribute('aria-describedby', /.*/);
  await expect(field).toHaveAccessibleName(name);
  await expect(field).toHaveAccessibleDescription('');
}

const students = {
  en: { name: 'Student name', year: 'School year', add: 'Add student', rule: "Give the student's name in 1 to 80 characters." },
  ms: { name: 'Nama pelajar', year: 'Tahun persekolahan', add: 'Tambah pelajar', rule: 'Berikan nama pelajar dalam 1 hingga 80 aksara.' },
  'zh-Hans': { name: '学生姓名', year: '就读年级', add: '添加学生', rule: '请输入学生姓名，1 至 80 个字符。' },
};

for (const [lang, t] of Object.entries(students)) {
  test(`students form in ${lang}: the label names the field, the message describes it`, async ({ page }) => {
    if (lang !== 'en') {
      await open(page, '/', { interactive: false });
      await page.locator(`button[name="culture"][value="${lang}"]`).click();
      await expect(page.locator('html')).toHaveAttribute('lang', lang);
    }
    await open(page, '/students');
    const name = page.locator('#student-name');
    const year = page.locator('#student-level');
    await expectFine(name, t.name);

    await page.getByRole('button', { name: t.add, exact: true }).click();
    await expectWrong(name, t.name, t.rule);
    await expect(name).toHaveAttribute('aria-describedby', 'student-name-error');
    await expect(page.locator('#student-name-error')).toHaveText(t.rule);
    await expectWrong(year, t.year, await page.locator('#student-level-error').innerText());
    // the label is found by its own words now (before, the message was part of it)
    await expect(page.getByLabel(t.name, { exact: true })).toHaveId('student-name');
    await expectAccessible(page, `students form with errors in ${lang}`);

    await name.fill('Pelajar Label (demo)');
    await page.getByRole('button', { name: t.add, exact: true }).click();
    await expectFine(name, t.name);
    await expect(year).toHaveAttribute('aria-invalid', 'true'); // still wrong: only the fixed one is cleared

    if (lang !== 'en') {
      await page.locator('button[name="culture"][value="en"]').click();
      await expect(page.locator('html')).toHaveAttribute('lang', 'en');
    }
  });
}

test('staff: the new account password and the reset password say what is wrong', async ({ page }) => {
  await open(page, '/staff');
  const boon = page.locator('ul.people > li').filter({ hasText: 'boon' });
  await boon.getByRole('button', { name: 'Reset password' }).click();
  const reset = boon.locator('input[type="password"]');
  await expectFine(reset, 'New password for boon');
  await reset.fill('short');
  await reset.press('Enter');
  await expectWrong(reset, 'New password for boon', 'Use at least 10 characters.');
  await expect(reset).toBeFocused();
  await boon.getByRole('button', { name: 'Cancel' }).click();

  // a teacher without a sign-in, so the add form shows (the demo seed gives every teacher one)
  await open(page, '/manage');
  await page.locator('#new-teacher').fill('Teacher Label (e2e)');
  await page.getByRole('button', { name: 'Add teacher' }).click();
  await expect(page.locator('#page-notice')).toContainText('Teacher Label (e2e)');
  await open(page, '/staff');
  await page.locator('#add-teacher').selectOption({ label: 'Teacher Label (e2e)' });
  const add = page.locator('#add-password');
  await page.locator('#add-user-name').fill('label.check');
  await add.fill('short');
  await page.getByRole('button', { name: 'Add sign-in' }).click();
  await expectWrong(add, 'First password', 'Use at least 10 characters.');
  await expectFine(page.locator('#add-user-name'), 'User name');
});

test('class form: seats and a time range that ends before it starts', async ({ page }) => {
  await open(page, '/classes/new');
  await page.locator('#class-teacher').selectOption({ index: 1 }); // the live check starts with a teacher or room
  const seats = page.locator('#class-seats');
  await seats.fill('0');
  await seats.press('Tab');
  await expectWrong(seats, 'Seats', 'A class needs at least 1 seat.');

  const starts = page.getByLabel('Starts', { exact: true });
  const ends = page.getByLabel('Ends', { exact: true });
  await starts.fill('17:00');
  await ends.fill('16:00');
  await ends.press('Tab');
  await expect(page.locator('#class-time-error')).toBeVisible();
  const why = await page.locator('#class-time-error').innerText();
  expect(why.trim()).not.toBe('');
  await expectWrong(starts, 'Starts', why.replace(/\s+/g, ' ').trim());
  await expectWrong(ends, 'Ends', why.replace(/\s+/g, ' ').trim());
  await expectAccessible(page, 'class form with field errors');

  await seats.fill('8');
  await seats.press('Tab');
  await expectFine(seats, 'Seats');
});

test('teachers and rooms: room seats below a coming class', async ({ page }) => {
  await open(page, '/manage');
  const rooms = page.locator('section[aria-labelledby="rooms-h"]');
  const busy = rooms.locator('ul.people > li').filter({ hasText: /\d+ coming class/ }).first();
  await busy.getByRole('button', { name: 'Edit' }).click();
  const seats = page.locator('#edit-seats');
  await expectFine(seats, 'Seats');
  await seats.fill('1');
  await rooms.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('#edit-seats-error')).toBeVisible();
  const why = (await page.locator('#edit-seats-error').innerText()).trim();
  expect(why).toContain('still meets here');
  await expectWrong(seats, 'Seats', why);
  await expectFine(page.locator('#edit-name'), 'Name');
});
