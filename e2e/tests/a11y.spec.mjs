// axe-core (WCAG 2.2 AA + best practices) on every staff page, for both roles, at desktop and phone width,
// in all three languages, and in the states that only show after something went wrong.
import { test, expect } from '@playwright/test';
import { asAdmin, asTeacher, classId, expectAccessible, open, seededSession } from './support.mjs';

const widths = [{ width: 1280, height: 900 }, { width: 390, height: 844 }];

test.describe('front desk (admin)', () => {
  test.use(asAdmin);

  for (const viewport of widths) {
    test(`every page at ${viewport.width} px`, async ({ page }) => {
      await page.setViewportSize(viewport);
      const full = await classId(page.request, 'Form 1 Bahasa Melayu'); // full: offers and a waiting list
      const { id, date } = await seededSession(page.request);
      const pages = [
        ['/', false], ['/classes/new', true], [`/classes/${id}`, true], [`/classes/${full}/roster`, true],
        [`/classes/${id}/attendance/${date}`, true], ['/students', true], ['/manage', true], ['/staff', true],
      ];
      for (const [path, interactive] of pages) {
        await open(page, path, { interactive });
        await expectAccessible(page, `${path} at ${viewport.width} px`);
      }
    });
  }

  for (const lang of ['ms', 'zh-Hans']) {
    test(`pages in ${lang}`, async ({ page }) => {
      await open(page, '/', { interactive: false });
      await page.locator(`button[name="culture"][value="${lang}"]`).click();
      await expect(page.locator('html')).toHaveAttribute('lang', lang);
      const full = await classId(page.request, 'Form 1 Bahasa Melayu');
      const { id, date } = await seededSession(page.request);
      for (const path of ['/', '/classes/new', `/classes/${full}/roster`, `/classes/${id}/attendance/${date}`, '/students', '/manage', '/staff']) {
        await open(page, path, { interactive: path !== '/' });
        await expectAccessible(page, `${path} in ${lang}`);
      }
      await page.locator('button[name="culture"][value="en"]').click();
      await expect(page.locator('html')).toHaveAttribute('lang', 'en');
    });
  }

  test('error states: class form, students, teachers and rooms', async ({ page }) => {
    // A class that clashes with Form 4 Add Maths (same teacher and room, Monday 16:00-17:30).
    const id = await classId(page.request, 'Form 4 Add Maths');
    const existing = await (await page.request.get(`/api/classes/${id}`)).json();
    await open(page, '/classes/new');
    await page.getByLabel('Class name', { exact: true }).fill('Clash check (e2e)');
    await page.getByLabel('Level', { exact: true }).fill('Form 4');
    await page.getByLabel('Subject', { exact: true }).selectOption({ index: 1 });
    await page.getByLabel('Teacher', { exact: true }).selectOption(String(existing.teacher.id));
    await page.getByLabel('Room', { exact: true }).selectOption(String(existing.room.id));
    await page.getByLabel(/^Day/).selectOption(existing.day); // this label wraps its select, so its text holds the options
    await page.getByLabel('Starts', { exact: true }).fill(existing.start.slice(0, 5));
    await page.getByLabel('Ends', { exact: true }).fill(existing.end.slice(0, 5));
    await page.getByLabel('Ends', { exact: true }).press('Tab');
    await expect(page.locator('.checkpanel')).toContainText('Form 4 Add Maths');
    await expect(page.getByRole('button', { name: 'Save class' })).toBeDisabled();
    await expectAccessible(page, 'class form with a clash');

    await open(page, '/students');
    await page.getByRole('button', { name: 'Add student' }).click();
    await expect(page.locator('.fielderror').first()).toBeVisible();
    await expectAccessible(page, 'students form with field errors');

    await open(page, '/manage');
    await page.getByRole('button', { name: 'Add teacher' }).click();
    await expect(page.locator('section[aria-labelledby="teachers-h"] .fielderror')).toBeVisible();
    const busy = page.locator('section[aria-labelledby="teachers-h"] ul.people > li').filter({ hasText: /\d+ coming class/ }).first();
    await busy.getByRole('button', { name: 'Retire' }).click();
    await expect(page.locator('.notice.bad')).toContainText('still teaches');
    await expectAccessible(page, 'teachers and rooms with a refusal');
  });
});

test.describe('teacher', () => {
  test.use(asTeacher);

  for (const viewport of widths) {
    test(`own pages and a refused page at ${viewport.width} px`, async ({ page }) => {
      await page.setViewportSize(viewport);
      await open(page, '/', { interactive: false });
      await expectAccessible(page, 'my timetable');
      const mine = await (await page.request.get('/api/classes')).json();
      expect(mine.length).toBeGreaterThan(0);
      await open(page, `/classes/${mine[0].id}/roster`);
      await expectAccessible(page, 'read-only roster');
      await open(page, `/classes/${mine[0].id}/attendance`);
      await expectAccessible(page, 'attendance sheet');
      await open(page, '/students', { interactive: false });
      await expect(page.locator('h1')).toBeVisible();
      await expectAccessible(page, 'not for this account');
    });
  }
});

test('sign-in page, also after a wrong password', async ({ browser }) => {
  const context = await browser.newContext({ locale: 'en-GB' });
  const page = await context.newPage();
  await open(page, '/login', { interactive: false });
  await expectAccessible(page, 'sign-in');
  await page.getByLabel('User name').fill('admin');
  await page.getByLabel('Password').fill('not-the-password');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.notice.bad')).toBeVisible();
  await expectAccessible(page, 'sign-in with an error');
  await context.close();
});
