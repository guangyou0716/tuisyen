// Keyboard use: after an in-place change the focus must land somewhere sensible, never on the page body
// (where a keyboard or screen-reader user would have to start again from the top). Also: a visible focus
// ring, and no sideways scrolling at 320 px (WCAG 1.4.10 reflow; the timetable grid itself may scroll).
import { test, expect } from '@playwright/test';
import { AxeBuilder } from '@axe-core/playwright';
import { asAdmin, asTeacher, classId, open, seededSession } from './support.mjs';

test.use(asAdmin);

test('attendance: marking keeps focus on the pressed button; make-up list and cancel step move focus and back', async ({ page }) => {
  const { id, date } = await seededSession(page.request);
  await open(page, `/classes/${id}/attendance/${date}`);
  const row = name => page.locator('li.markrow').filter({ hasText: name });

  // Someone the seed marked present: late, then present again (no make-up credit involved).
  const someone = row(await page.locator('li.markrow.present .who strong').first().innerText());
  const late = someone.getByRole('button', { name: 'Late' });
  await late.focus();
  await page.keyboard.press('Enter');
  await expect(late).toHaveAttribute('aria-pressed', 'true');
  await expect(late).toBeFocused();
  const present = someone.getByRole('button', { name: 'Present' });
  await page.keyboard.press('Shift+Tab');
  await expect(present).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(present).toHaveAttribute('aria-pressed', 'true');
  await expect(present).toBeFocused();

  const book = row('Marcus').getByRole('button', { name: 'Book make-up' });
  await book.focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#choices')).toBeFocused();
  await page.locator('#choices').getByRole('button', { name: 'Close' }).focus();
  await page.keyboard.press('Enter');
  await expect(book).toBeFocused();

  const cancel = row('Owen').getByRole('button', { name: 'Cancel make-up' });
  await cancel.focus();
  await page.keyboard.press('Enter');
  const yes = row('Owen').getByRole('button', { name: 'Yes, cancel booking' });
  await expect(yes).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter'); // Keep
  await expect(cancel).toBeFocused();
});

test('staff accounts: confirm step, keep, reset password form and its cancel', async ({ page }) => {
  await open(page, '/staff');
  const boon = page.locator('ul.people > li').filter({ hasText: 'boon' });
  const off = boon.getByRole('button', { name: 'Turn off' });
  await off.focus();
  await page.keyboard.press('Enter');
  await expect(boon.getByRole('button', { name: /^Yes, turn off/ })).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter'); // Keep
  await expect(off).toBeFocused();

  const reset = boon.getByRole('button', { name: 'Reset password' });
  await reset.focus();
  await page.keyboard.press('Enter');
  const field = boon.locator('input[type="password"]');
  await expect(field).toBeFocused();
  await page.keyboard.type('short');
  await page.keyboard.press('Enter');
  await expect(boon.locator('.fielderror')).toBeVisible();
  await expect(field).toBeFocused();
  await boon.getByRole('button', { name: 'Cancel' }).click();
  await expect(reset).toBeFocused();

  // Turning off for real: the button is gone, focus goes to the answer.
  await off.focus();
  await page.keyboard.press('Enter');
  await expect(boon.getByRole('button', { name: /^Yes, turn off/ })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('boon');
  await boon.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.locator('#page-notice')).toBeFocused();
});

test('teachers and rooms: rename form, cancel, refusal and field errors', async ({ page }) => {
  await open(page, '/manage');
  const teachers = page.locator('section[aria-labelledby="teachers-h"]');
  const first = teachers.locator('ul.people > li').first();
  const rename = first.getByRole('button', { name: 'Rename' });
  await rename.focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#edit-name')).toBeFocused();
  await teachers.getByRole('button', { name: 'Cancel' }).click();
  await expect(rename).toBeFocused();

  const busy = teachers.locator('ul.people > li').filter({ hasText: /\d+ coming class/ }).first();
  await busy.getByRole('button', { name: 'Retire' }).focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('still teaches');

  await teachers.getByRole('button', { name: 'Add teacher' }).click();
  await expect(page.locator('#new-teacher')).toBeFocused();
  const rooms = page.locator('section[aria-labelledby="rooms-h"]');
  await page.locator('#new-room').fill('Room E2E');
  await page.locator('#new-room-seats').fill('0');
  await rooms.getByRole('button', { name: 'Add room' }).click();
  await expect(page.locator('#new-room-seats')).toBeFocused();
});

test('roster: withdraw asks first, keep goes back, and the answer takes the focus', async ({ page }) => {
  const id = await classId(page.request, 'Form 4 Add Maths');
  await open(page, `/classes/${id}/roster`);
  const enrolled = page.locator('section[aria-labelledby="enrolled-h"] ul.people > li').first();
  const withdraw = enrolled.getByRole('button', { name: 'Withdraw' });
  await withdraw.focus();
  await page.keyboard.press('Enter');
  const yes = enrolled.getByRole('button', { name: /^Yes, withdraw/ });
  await expect(yes).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter'); // Keep
  await expect(withdraw).toBeFocused();
});

test('students: a form with errors puts focus on the first wrong field, a new student on the answer', async ({ page }) => {
  await open(page, '/students');
  await page.locator('#student-name').fill('Pelajar Ujian (demo)');
  await page.getByRole('button', { name: 'Add student' }).click();
  await expect(page.locator('#student-level')).toBeFocused();
  // what a screen reader announces on arrival: the label as the name, the message as the description
  await expect(page.locator('#student-level')).toHaveAccessibleName('School year');
  await expect(page.locator('#student-level')).toHaveAccessibleDescription(await page.locator('#student-level-error').innerText());
  await page.locator('#student-level').fill('Form 2');
  await page.locator('#guardian-name').fill('Penjaga Ujian (demo)');
  await page.getByRole('button', { name: 'Add student' }).click();
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('Pelajar Ujian (demo)');
});

test('the focus ring is visible on links and buttons', async ({ page }) => {
  await open(page, '/', { interactive: false });
  await page.locator('a.brand').focus();
  await page.keyboard.press('Tab');
  const ring = await page.evaluate(() => {
    const s = getComputedStyle(document.activeElement);
    return { style: s.outlineStyle, width: parseFloat(s.outlineWidth), color: s.outlineColor };
  });
  expect(ring.style).toBe('solid');
  expect(ring.width).toBeGreaterThanOrEqual(2);
  expect(ring.color).toBe('rgb(36, 83, 199)'); // --brand: 6.7:1 on white
});

test('no sideways scrolling at 320 px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 700 });
  const { id, date } = await seededSession(page.request);
  const full = await classId(page.request, 'Form 1 Bahasa Melayu');
  for (const [path, interactive] of [['/', false], ['/classes/new', true], [`/classes/${full}/roster`, true],
    [`/classes/${id}/attendance/${date}`, true], ['/students', true], ['/manage', true], ['/staff', true]]) {
    await open(page, path, { interactive });
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow, `${path} scrolls sideways at 320 px`).toBeLessThanOrEqual(0);
  }
});

test('header: the signed-in name stays on one line beside Sign out, and the bar never scrolls sideways', async ({ page }) => {
  for (const lang of ['en', 'ms', 'zh-Hans']) {
    await page.setViewportSize({ width: 1280, height: 700 });
    await open(page, '/', { interactive: false });
    await page.locator(`button[name="culture"][value="${lang}"]`).click();
    await expect(page.locator('html')).toHaveAttribute('lang', lang);
    for (const width of [1280, 1200, 1180, 1100, 1000, 900, 760, 600]) {
      await page.setViewportSize({ width, height: 700 });
      const bar = await page.evaluate(() => {
        const who = document.querySelector('.topbar .signout .who');
        const out = document.querySelector('.topbar .signout button').getBoundingClientRect();
        const name = who.getBoundingClientRect();
        const text = document.createRange(); // one rect per line of text (the span itself is one flex item box)
        text.selectNodeContents(who);
        return {
          lines: new Set([...text.getClientRects()].map(r => Math.round(r.top))).size,
          beside: name.right <= out.left && Math.abs((name.top + name.bottom) / 2 - (out.top + out.bottom) / 2) < 4,
          sticksOut: [...document.querySelectorAll('.topbar *')].some(e => e.getBoundingClientRect().right > innerWidth + 0.5),
        };
      });
      expect(bar, `${lang} at ${width} px`).toEqual({ lines: 1, beside: true, sticksOut: false });
    }
  }
  await page.locator('button[name="culture"][value="en"]').click();
});

// The room grid scrolls sideways on a phone. On a day where the signed-in teacher has no class it holds no
// link, so the grid itself must take the focus and scroll with the arrow keys (axe: scrollable-region-focusable).
test.describe('timetable grid on a phone', () => {
  for (const [who, use] of [['teacher', asTeacher], ['front desk', asAdmin]]) {
    test.describe(who, () => {
      test.use(use);
      test(`every day at 390 px: the grid is keyboard-reachable and scrolls with the arrow keys (${who})`, async ({ page }) => {
        await page.setViewportSize({ width: 390, height: 844 });
        for (const day of ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']) {
          await open(page, `/?day=${day}`, { interactive: false });
          const grid = page.locator('section.grid');
          await expect(grid, day).toHaveAttribute('tabindex', '0');
          const result = await new AxeBuilder({ page }).withRules(['scrollable-region-focusable']).analyze();
          expect(result.violations.map(v => v.id), `${day}: scrollable region`).toEqual([]);
          if (await grid.evaluate(e => e.scrollWidth > e.clientWidth)) {
            await grid.focus();
            await expect(grid).toBeFocused();
            await page.keyboard.press('ArrowRight');
            await expect.poll(() => grid.evaluate(e => e.scrollLeft), `${day}: arrow key scrolls the grid`).toBeGreaterThan(0);
          }
        }
      });
    });
  }
});
