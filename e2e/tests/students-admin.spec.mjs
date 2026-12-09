// I20-17b: the front desk corrects a student, marks one as left (the class place ends) and brings them back, on the
// Students page. Focus after each step, axe on each state, BM / 中文 labels. Uses its own student in Form 3 English
// (a class no other test reads), so it does not change what other tests expect.
import { test, expect } from '@playwright/test';
import { asAdmin, classId, expectAccessible, open } from './support.mjs';

test.use(asAdmin);

async function addStudent(page, name) {
  await open(page, '/students');
  await page.locator('#student-name').fill(name);
  await page.locator('#student-level').fill('Form 3');
  await page.locator('#student-guardian').selectOption({ index: 1 }); // an existing guardian
  await page.getByRole('button', { name: 'Add student' }).click();
  await expect(page.locator('#page-notice')).toContainText(name);
}

async function enrol(page, classIdValue, name) {
  await open(page, `/classes/${classIdValue}/roster`);
  await page.locator('.enrolpanel select').selectOption({ label: `${name} (Form 3)` });
  await page.getByRole('button', { name: 'Enrol', exact: true }).click();
  await expect(page.locator('#page-notice')).toContainText(name);
}

test('front desk corrects a student, marks them as left and brings them back', async ({ page }) => {
  const english = await classId(page.request, 'Form 3 English');
  await addStudent(page, 'Edit Me (demo)');
  await enrol(page, english, 'Edit Me (demo)');

  // Edit: the card opens with the fields filled in and the focus on the name.
  await open(page, '/students');
  await page.getByRole('button', { name: 'Edit Edit Me (demo)' }).click();
  const card = page.locator('#student-edit-card');
  await expect(card.getByRole('heading', { level: 2 })).toHaveText('Edit Edit Me (demo)');
  await expect(page.locator('#edit-name')).toBeFocused();
  await expect(page.locator('#edit-level')).toHaveValue('Form 3');
  await expectAccessible(page, 'student edit card');

  // A wrong field keeps the card open, says why and takes the focus.
  await page.locator('#edit-name').fill('');
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.locator('#edit-name')).toBeFocused();
  await expect(page.locator('#edit-name')).toHaveAttribute('aria-invalid', 'true');
  await expect(page.locator('#edit-name')).toHaveAccessibleDescription(await page.locator('#edit-name-error').innerText());
  await expectAccessible(page, 'student edit card with an error');

  // Cancel gives the focus back to the Edit button.
  await card.getByRole('button', { name: 'Cancel' }).click();
  await expect(card).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Edit Edit Me (demo)' })).toBeFocused();

  // Save: the answer takes the focus and the list shows the new details.
  await page.getByRole('button', { name: 'Edit Edit Me (demo)' }).click();
  await page.locator('#edit-name').fill('Edited Name (demo)');
  await page.locator('#edit-level').fill('Form 3 Bestari');
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('Saved: Edited Name (demo), Form 3 Bestari');
  await expect(page.locator('table.list tbody tr', { hasText: 'Edited Name (demo)' })).toContainText('Form 3 Bestari');

  // Mark as left asks first; Keep goes back; Yes ends the place and lists the student under "Students who left".
  await page.getByRole('button', { name: 'Edit Edited Name (demo)' }).click();
  await page.getByRole('button', { name: 'Mark as left' }).click();
  const yes = page.getByRole('button', { name: 'Yes, Edited Name (demo) has left' });
  await expect(yes).toBeFocused();
  await page.getByRole('button', { name: 'Keep' }).click();
  await expect(page.getByRole('button', { name: 'Mark as left' })).toBeFocused();
  await page.getByRole('button', { name: 'Mark as left' }).click();
  await yes.click();
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('Edited Name (demo) has left. Places ended: Form 3 English.');
  await expect(page.locator('table.list tbody tr', { hasText: 'Edited Name (demo)' })).toHaveCount(0);
  const leftList = page.locator('section.leftlist');
  await expect(leftList.getByRole('heading', { level: 2 })).toContainText('Students who left');
  await expect(leftList).toContainText('Edited Name (demo)');
  await expectAccessible(page, 'students page with students who left');

  // The roster no longer has the student.
  const roster = await (await page.request.get(`/api/classes/${english}/roster`)).json();
  expect(roster.enrolled.map(p => p.student.name)).not.toContain('Edited Name (demo)');

  // Bring back: listed again, the old place stays ended.
  await open(page, '/students');
  await page.getByRole('button', { name: 'Bring back Edited Name (demo)' }).click();
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toContainText('Edited Name (demo) is back on the list');
  await expect(page.locator('table.list tbody tr', { hasText: 'Edited Name (demo)' })).toHaveCount(1);
  await expect(page.locator('section.leftlist', { hasText: 'Edited Name (demo)' })).toHaveCount(0);
});

for (const [culture, edit, markLeft, save] of [['ms', 'Sunting', 'Tandakan sudah berhenti', 'Simpan perubahan'], ['zh-Hans', '编辑', '标记为已离开', '保存修改']]) {
  test(`edit card in ${culture}`, async ({ page, context }) => {
    await context.addCookies([{ name: '.AspNetCore.Culture', value: `c=${culture}|uic=${culture}`, url: process.env.BASE ?? 'http://127.0.0.1:5081' }]);
    await open(page, '/students');
    await page.locator('table.list tbody tr').first().getByRole('button', { name: new RegExp(`^${edit}`) }).click();
    const card = page.locator('#student-edit-card');
    await expect(card.getByRole('heading', { level: 2 })).toContainText(edit);
    await expect(card.getByRole('button', { name: markLeft })).toBeVisible();
    await expect(card.getByRole('button', { name: save })).toBeVisible();
    await expectAccessible(page, `student edit card (${culture})`);
  });
}
