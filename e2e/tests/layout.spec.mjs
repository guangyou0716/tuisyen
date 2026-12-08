// Narrow and in-between widths (I20-9c): no page scrolls sideways and nothing sticks out of its box, in every
// language. Plain 1fr grid tracks never shrink below their content, so long day names (timetable tabs at 570-660 px),
// the class form's two columns (570-640 px) and long BM headings on the students page (<= 340 px) used to push the
// whole page sideways. The timetable room grid and the students table may scroll inside their own card.
import { test, expect } from '@playwright/test';
import { asAdmin, classId, open, seededSession } from './support.mjs';

test.use(asAdmin);

const WIDTHS = [320, 340, 360, 390, 480, 560, 570, 600, 640, 660, 690, 720, 768, 860, 900, 1024, 1280];

/** Sideways scroll of the page, plus elements whose own content is wider than their box (inner scroll areas,
 *  ellipsis text and screen-reader-only text are allowed to be). */
const measure = () => {
  const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
  const spilling = [...document.querySelectorAll('main *, .page *')].filter(e => {
    const cs = getComputedStyle(e);
    if (cs.display === 'inline' || e.clientWidth === 0 || e.classList.contains('visually-hidden')) return false;
    if (['auto', 'scroll'].includes(cs.overflowX) || cs.textOverflow === 'ellipsis') return false;
    if (e.closest('.grid')) return false; // the room grid scrolls inside its card
    return e.scrollWidth > e.clientWidth + 1;
  }).slice(0, 3).map(e => `${e.tagName.toLowerCase()}.${[...e.classList].join('.')} ${e.scrollWidth}>${e.clientWidth}`);
  return { overflow: Math.max(overflow, 0), spilling };
};

test('every main page fits from 320 to 1280 px in English, Bahasa Melayu and Chinese', async ({ page }) => {
  test.setTimeout(180_000);
  const { id, date } = await seededSession(page.request);
  const full = await classId(page.request, 'Form 1 Bahasa Melayu');
  const pages = [['/', false], ['/classes/new', true], [`/classes/${full}/roster`, true],
    [`/classes/${id}/attendance/${date}`, true], ['/students', true], ['/manage', true], ['/staff', true], ['/parent', false]];
  for (const lang of ['en', 'ms', 'zh-Hans']) {
    await page.setViewportSize({ width: 1280, height: 800 });
    await open(page, '/', { interactive: false });
    await page.locator(`button[name="culture"][value="${lang}"]`).click();
    await expect(page.locator('html')).toHaveAttribute('lang', lang);
    for (const [path, interactive] of pages) {
      await open(page, path, { interactive });
      for (const width of WIDTHS) {
        await page.setViewportSize({ width, height: 800 });
        expect(await page.evaluate(measure), `${lang} ${path} at ${width} px`).toEqual({ overflow: 0, spilling: [] });
      }
    }
  }
  await page.locator('button[name="culture"][value="en"]').click();
});

test('class form: start/end and first/last date never get too narrow to show their value', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await open(page, '/', { interactive: false });
  await page.locator('button[name="culture"][value="ms"]').click();
  await expect(page.locator('html')).toHaveAttribute('lang', 'ms');
  await open(page, '/classes/new');
  for (const width of [320, 390, 600, 640, 870, 1024, 1280]) {
    await page.setViewportSize({ width, height: 800 });
    const widths = await page.locator('.pair input').evaluateAll(all => all.map(i => Math.round(i.getBoundingClientRect().width)));
    expect(widths, `at ${width} px`).toHaveLength(4);
    for (const w of widths) expect(w, `date/time input at ${width} px`).toBeGreaterThanOrEqual(150);
  }
  await page.locator('button[name="culture"][value="en"]').click();
});

test('timetable day tabs: seven in a row when they fit, two rows below 720 px, each tab keeps its text inside', async ({ page }) => {
  await open(page, '/', { interactive: false });
  for (const [width, perRow] of [[1280, 7], [760, 7], [720, 4], [600, 4], [320, 4]]) {
    await page.setViewportSize({ width, height: 800 });
    const tops = await page.locator('.daytabs .tab').evaluateAll(all => all.map(t => Math.round(t.getBoundingClientRect().top)));
    expect(tops.filter(t => t === tops[0]), `tabs on the first row at ${width} px`).toHaveLength(perRow);
  }
});
