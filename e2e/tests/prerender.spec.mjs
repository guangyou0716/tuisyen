// I20-16: the live (interactive) page takes over from the prerendered one without a flash. Before, every interactive
// page loaded its data again when the circuit started: the roster, attendance, class form and next-term pages showed
// their Loading line for a moment (the heading and form gone), and the students, staff and teachers & rooms pages
// showed empty lists with counts of 0. Now the prerender's data is handed over ([PersistentState]).
// Records, from the first byte of the page, whether a Loading line ever appears and every heading + summary line shown.
import { test, expect } from '@playwright/test';
import { asAdmin, asTeacher, classId, seededSession } from './support.mjs';

const recorder = () => {
  window.__flash = { loading: false, heads: [] };
  const look = () => {
    if (document.querySelector('[data-loading]')) window.__flash.loading = true;
    const h1 = document.querySelector('h1');
    const head = h1 ? `${h1.textContent.trim()} | ${h1.parentElement.querySelector('p.sub')?.textContent.replace(/\s+/g, ' ').trim() ?? ''}` : '(no heading)';
    if (window.__flash.heads.at(-1) !== head) window.__flash.heads.push(head);
  };
  window.__flashReset = () => { window.__flash = { loading: false, heads: [] }; look(); };
  const start = () => { look(); new MutationObserver(look).observe(document.documentElement, { childList: true, subtree: true, characterData: true }); };
  if (document.documentElement) start(); else document.addEventListener('readystatechange', start, { once: true });
};

/** Collects console errors (a state that failed to restore would break the circuit and log one). */
function consoleErrors(page) {
  const errors = [];
  page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('pageerror', e => errors.push(String(e)));
  return errors;
}

/** Waits until the live page is up (interactive mark) and a little longer, so a late re-render would be seen too. */
async function settled(page) {
  await page.waitForFunction(p => document.body?.dataset.interactive === p, new URL(page.url()).pathname);
  await page.waitForTimeout(400);
  return page.evaluate(() => window.__flash);
}

async function expectNoFlash(page, path) {
  await page.goto(path);
  const seen = await settled(page);
  expect(seen.loading, `${path}: Loading line shown`).toBe(false);
  expect(seen.heads, `${path}: heading and summary stay as prerendered`).toHaveLength(1);
  expect(seen.heads[0], `${path}: has a heading`).not.toBe('(no heading)');
  return seen.heads[0];
}

test.describe('admin', () => {
  test.use(asAdmin);

  test('interactive pages show their prerendered content straight away', async ({ page }) => {
    const errors = consoleErrors(page);
    await page.addInitScript(recorder);
    const id = await classId(page.request, 'Form 1 Bahasa Melayu');
    const session = await seededSession(page.request);
    const students = (await (await page.request.get('/api/students')).json()).length;
    for (const path of [
      `/classes/${id}/roster`, `/classes/${session.id}/attendance/${session.date}`, `/classes/${session.id}/attendance`,
      `/classes/${id}`, '/classes/new', `/classes/${id}/next-term`, '/students', '/staff', '/manage',
    ]) {
      const head = await expectNoFlash(page, path);
      if (path === '/students') expect(head, 'student count as loaded').toContain(String(students));
    }
    expect(errors, 'console errors').toEqual([]);
  });

  test('the live page still works with the handed-over data', async ({ page }) => {
    await page.addInitScript(recorder);
    const id = await classId(page.request, 'Form 1 Bahasa Melayu');
    await expectNoFlash(page, `/classes/${id}`);
    // The form was filled from the handed-over data: the clash check answers for it, and the name is the class's.
    await expect(page.locator('#class-name')).toHaveValue('Form 1 Bahasa Melayu');
    await expect(page.getByRole('button', { name: 'Save class' })).toBeEnabled();
    // A search on the students page reads the database again (not the handed-over list).
    await expectNoFlash(page, '/students');
    await expect(page.locator('table.list tbody tr').first()).toBeVisible();
    await page.getByRole('searchbox', { name: 'Search' }).fill('zzz-nobody');
    await expect(page.locator('table.list tbody tr')).toHaveCount(0);
  });

  test('no flash after an in-app (enhanced) navigation either', async ({ page }) => {
    const errors = consoleErrors(page);
    await page.addInitScript(recorder);
    await page.goto('/');
    await expect(page.locator('h1')).toBeVisible();
    for (const link of ['Students', 'Teachers & rooms', 'Staff', 'New class']) {
      await page.evaluate(() => window.__flashReset());
      await page.getByRole('navigation', { name: 'Main' }).first().getByRole('link', { name: link, exact: true }).click();
      const seen = await settled(page);
      expect(seen.loading, `${link}: Loading line shown`).toBe(false);
      // The old page's heading, then the new one; never an empty or 0-count version in between.
      expect(seen.heads.slice(1), `${link}: heading and summary after the navigation`).toHaveLength(1);
    }
    expect(errors, 'console errors').toEqual([]);
  });
});

test.describe('teacher', () => {
  test.use(asTeacher);

  test('own roster and attendance show their prerendered content straight away', async ({ page }) => {
    await page.addInitScript(recorder);
    const mine = await (await page.request.get('/api/classes')).json();
    await expectNoFlash(page, `/classes/${mine[0].id}/roster`);
    await expectNoFlash(page, `/classes/${mine[0].id}/attendance`);
  });
});
