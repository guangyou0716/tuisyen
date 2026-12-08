// Parent view by one-time code (I20-13): the front desk issues a code on the Students page, a parent types it on the
// public /parent page and sees that child once. axe on every state, EN / BM / Chinese, focus, no sideways scrolling.
// Wrong codes count against the per-address limit (10 per 15 min), so this file makes only a few.
import { test, expect } from '@playwright/test';
import { asAdmin, expectAccessible, open } from './support.mjs';

const CODE = /^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$/;
const sideways = () => document.documentElement.scrollWidth - document.documentElement.clientWidth;

const texts = {
  en: { label: 'Code', show: 'Show', bad: 'This code is not valid', used: 'This code is now used' },
  ms: { label: 'Kod', show: 'Papar', bad: 'Kod ini tidak sah', used: 'Kod ini sudah digunakan' },
  'zh-Hans': { label: '代码', show: '查看', bad: '此代码无效', used: '此代码已使用' },
};

/** Signs in as the front desk, issues a code for `student` on the Students page; returns the open page and the code. */
async function issue(browser, student) {
  const context = await browser.newContext(asAdmin);
  const page = await context.newPage();
  await open(page, '/students');
  await page.getByRole('button', { name: `Parent code for ${student}` }).click();
  const card = page.locator('#parent-code-card');
  await expect(card).toBeFocused();
  await expect(card.getByRole('heading', { level: 2 })).toHaveText(`Parent code for ${student}`);
  const code = (await card.locator('.parentcode code').innerText()).trim();
  expect(code).toMatch(CODE);
  return { context, page, code };
}

async function parentPage(browser, lang = 'en') {
  const context = await browser.newContext({ locale: 'en-GB' });
  const page = await context.newPage();
  await open(page, '/parent', { interactive: false });
  if (lang !== 'en') {
    await page.locator(`button[name="culture"][value="${lang}"]`).click();
    await expect(page.locator('html')).toHaveAttribute('lang', lang);
  }
  return { context, page };
}

async function submit(page, code, lang = 'en') {
  await page.getByLabel(texts[lang].label, { exact: true }).fill(code);
  await page.getByRole('button', { name: texts[lang].show }).click();
}

test('front desk: the code card is accessible, takes focus, and cancelling ends the code', async ({ browser }) => {
  const { context, page, code } = await issue(browser, 'Nur (demo)');
  await expectAccessible(page, 'students page with a parent code card');

  await page.getByRole('button', { name: 'Cancel this code' }).click();
  await expect(page.locator('#page-notice')).toBeFocused();
  await expect(page.locator('#page-notice')).toHaveText('The parent code for Nur (demo) is cancelled.');
  await expect(page.locator('#parent-code-card')).toHaveCount(0);

  const parent = await parentPage(browser);
  await submit(parent.page, code);
  await expect(parent.page.locator('#parent-code-error')).toContainText(texts.en.bad);
  await expect(parent.page.getByLabel('Code', { exact: true })).toHaveAttribute('aria-invalid', 'true');
  await expect(parent.page.getByLabel('Code', { exact: true })).toHaveValue(''); // the code is never echoed back
  await parent.context.close();

  // "Done" closes the card and puts focus back on the button that opened it.
  await page.getByRole('button', { name: 'Parent code for Nur (demo)' }).click();
  await expect(page.locator('#parent-code-card')).toBeFocused();
  await page.getByRole('button', { name: 'Done' }).click();
  await expect(page.getByRole('button', { name: 'Parent code for Nur (demo)' })).toBeFocused();
  await context.close();
});

for (const lang of Object.keys(texts)) {
  test(`parent in ${lang}: form, wrong code and the child's summary pass axe and fit 320 px`, async ({ browser }) => {
    const desk = await issue(browser, 'Owen (demo)'); // a new code cancels the previous one
    await desk.context.close();
    const { context, page } = await parentPage(browser, lang);
    const t = texts[lang];
    await expectAccessible(page, `parent form (${lang})`);

    await submit(page, 'ABCD-EFGH-JKMN-PQRS', lang);
    await expect(page.getByRole('alert')).toContainText(t.bad);
    await expectAccessible(page, `parent form with a wrong code (${lang})`);

    await submit(page, ` ${desk.code.toLowerCase()} `, lang); // case and spaces do not matter
    await expect(page.getByRole('status')).toContainText(t.used);
    await expect(page.getByRole('heading', { level: 2 })).toContainText('Owen (demo)');
    await expect(page.locator('main')).toContainText('Form 4 Add Maths');
    await expect(page.locator('main')).not.toContainText('Marcus (demo)'); // a classmate
    await expect(page.locator('main')).not.toContainText('Guardian');
    await expectAccessible(page, `parent summary (${lang})`);
    for (const width of [320, 390, 768, 1280]) {
      await page.setViewportSize({ width, height: 800 });
      expect(await page.evaluate(sideways), `${lang} summary at ${width} px`).toBe(0);
    }

    if (lang === 'en') {
      // Once only: the same code again is refused.
      await open(page, '/parent', { interactive: false });
      await submit(page, desk.code);
      await expect(page.getByRole('alert')).toContainText(t.bad);
    } else {
      await page.locator('button[name="culture"][value="en"]').click();
    }

    await context.close();
  });
}
