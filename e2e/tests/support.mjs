import { expect } from '@playwright/test';
import { AxeBuilder } from '@axe-core/playwright';

export const asAdmin = { storageState: '.auth/admin.json', locale: 'en-GB' };
export const asTeacher = { storageState: '.auth/aina.json', locale: 'en-GB' };

// WCAG 2.0 / 2.1 / 2.2 A and AA, plus axe's best practices (landmarks, one h1, heading order, ...).
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];

/** Runs axe on the page as it is now and fails with a readable list of what is wrong. */
export async function expectAccessible(page, what) {
  const result = await new AxeBuilder({ page }).withTags(TAGS).analyze();
  const found = result.violations.map(v => `${v.id} (${v.impact}): ${v.help}\n    ${v.nodes.slice(0, 5).map(n => n.target.join(' ')).join('\n    ')}`);
  expect(found, `axe on ${what}`).toEqual([]);
}

/** Opens a page and, for interactive (Blazor Server) pages, waits until its buttons work and its content is back. */
export async function open(page, path, { interactive = true } = {}) {
  await page.goto(path);
  await expect(page.locator('h1')).toBeVisible();
  if (interactive) {
    await page.waitForFunction(p => document.body.dataset.interactive === p, new URL(page.url()).pathname);
  }
}

/** Today's date in Malaysia (the centre's clock), yyyy-mm-dd. */
export const todayInMalaysia = () => new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kuala_Lumpur' });

export async function classId(request, name) {
  const classes = await (await request.get('/api/classes')).json();
  const found = classes.find(c => c.name === name);
  expect(found, `class "${name}" in the demo seed`).toBeTruthy();
  return found.id;
}

/** The session the demo seed marked: Form 4 Add Maths, last session before today. */
export async function seededSession(request) {
  const id = await classId(request, 'Form 4 Add Maths');
  const sessions = await (await request.get(`/api/classes/${id}/sessions`)).json();
  const date = sessions.dates.filter(d => d < todayInMalaysia()).at(-1);
  return { id, date };
}
