// Term roll-over (I20-15b): the front desk continues a class into the next term from its page. Preview, field errors,
// axe on each state, the new class's roster, and the "already continued" state. Runs last (file order): it ends the
// seeded Form 1 Bahasa Melayu class after the next term starts, which no other test depends on.
// Counts are read from the API first, so earlier tests that change this roster do not break it.
import { test, expect } from '@playwright/test';
import { asAdmin, classId, expectAccessible, open, todayInMalaysia } from './support.mjs';

test.use(asAdmin);

const sideways = () => document.documentElement.scrollWidth - document.documentElement.clientWidth;

test('front desk continues a class into the next term with its students and queue', async ({ page, request }) => {
  const id = await classId(request, 'Form 1 Bahasa Melayu');
  const before = await (await request.get(`/api/classes/${id}/roster`)).json();
  const enrolled = before.enrolled.length;
  const queue = before.offered.length + before.waiting.length;

  await open(page, `/classes/${id}/next-term`);
  await expect(page.locator('h1')).toHaveText('Continue into the next term');
  const preview = page.locator('.checkpanel');
  await expect(preview).toContainText(`Comes along: ${enrolled} enrolled, ${queue} waiting`);
  const save = page.getByRole('button', { name: 'Continue class' });
  await expect(save).toBeEnabled();
  const suggested = await page.locator('#next-starts').inputValue();
  expect(suggested > todayInMalaysia()).toBe(true); // tomorrow at the earliest
  await expectAccessible(page, 'next-term page');

  // Today is too soon: the field says why and the button waits.
  await page.locator('#next-starts').fill(todayInMalaysia());
  await page.locator('#next-starts').blur();
  await expect(page.locator('#next-dates-error')).toContainText('The new term must start on');
  await expect(page.locator('#next-starts')).toHaveAttribute('aria-invalid', 'true');
  await expect(save).toBeDisabled();
  await expectAccessible(page, 'next-term page with a date problem');

  // Narrow phones: the form still fits.
  await page.setViewportSize({ width: 320, height: 800 });
  expect(await page.evaluate(sideways)).toBeLessThanOrEqual(0);
  await page.setViewportSize({ width: 1280, height: 900 });

  await page.locator('#next-starts').fill(suggested);
  await page.locator('#next-starts').blur();
  await expect(save).toBeEnabled();
  await expect(page.locator('#next-dates-error')).toHaveCount(0);

  await Promise.all([page.waitForURL(u => /\/classes\/\d+\/roster$/.test(new URL(u).pathname)), save.click()]);
  const newId = Number(new URL(page.url()).pathname.split('/')[2]);
  expect(newId).not.toBe(id);
  await expect(page.locator('h1')).toHaveText('Form 1 Bahasa Melayu');

  const after = await (await request.get(`/api/classes/${newId}/roster`)).json();
  expect(after.enrolled.map(p => p.student.id).sort()).toEqual(before.enrolled.map(p => p.student.id).sort());
  expect(after.offered.length + after.waiting.length).toBe(queue);
  const created = await (await request.get(`/api/classes/${newId}`)).json();
  expect(created.startsOn).toBe(suggested);

  // The old class now points to the new one instead of offering a second roll-over.
  await open(page, `/classes/${id}/next-term`);
  await expect(page.locator('#page-notice')).toContainText('This class was already continued into a new term.');
  await expect(page.getByRole('link', { name: "Open the next term's class" })).toHaveAttribute('href', `/classes/${newId}/roster`);
  await expect(page.locator('#next-starts')).toHaveCount(0);
  await expectAccessible(page, 'next-term page of a class already continued');
});
