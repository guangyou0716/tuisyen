// The "interactive" mark on <body> (FocusingComponent -> js/focus.js) is what every browser test waits for before it
// clicks or runs axe. It must only appear once the page has loaded what it shows: right after the switch from the
// prerendered page to the live (interactive) one, a page first renders its Loading line (no h1, no buttons), and a
// mark set on that render let axe see a page without a heading (the "pages in ms" flake, page-has-heading-one).
// Records the page as it is at the very moment the mark is set, in all three languages.
import { test, expect } from '@playwright/test';
import { asAdmin, asTeacher, classId, seededSession } from './support.mjs';

async function stateWhenMarked(page, path) {
  await page.addInitScript(() => {
    window.__marked = null;
    const watch = () => new MutationObserver((changes, observer) => {
      if (!document.body.dataset.interactive || window.__marked) return;
      observer.disconnect();
      window.__marked = {
        path: document.body.dataset.interactive,
        h1: document.querySelectorAll('h1').length,
        loading: !!document.querySelector('main p.sub, p.sub') && [...document.querySelectorAll('p.sub')].some(p => /Loading|Memuatkan|加载/.test(p.textContent)),
      };
    }).observe(document.body, { attributes: true, attributeFilter: ['data-interactive'] });
    if (document.body) watch(); else document.addEventListener('DOMContentLoaded', watch);
  });
  await page.goto(path);
  await page.waitForFunction(() => window.__marked !== null);
  return page.evaluate(() => window.__marked);
}

test.describe('admin', () => {
  test.use(asAdmin);

  for (const culture of ['en', 'ms', 'zh-Hans']) {
    test(`marked interactive only after loading (${culture})`, async ({ page, context }) => {
      await context.addCookies([{ name: '.AspNetCore.Culture', value: `c=${culture}|uic=${culture}`, url: process.env.BASE ?? 'http://127.0.0.1:5081' }]);
      const full = await classId(page.request, 'Form 1 Bahasa Melayu');
      const { id, date } = await seededSession(page.request);
      for (const path of [`/classes/${id}/attendance/${date}`, `/classes/${id}/attendance`, `/classes/${full}/roster`, `/classes/${id}`, '/classes/new']) {
        for (let i = 0; i < 4; i++) {
          const state = await stateWhenMarked(page, path);
          expect(state, `${path} (${culture}) when marked`).toEqual({ path: new URL(page.url()).pathname, h1: 1, loading: false });
        }
      }
    });
  }
});

test.describe('teacher', () => {
  test.use(asTeacher);

  test('marked interactive only after loading: own attendance and roster', async ({ page }) => {
    const mine = await (await page.request.get('/api/classes')).json();
    for (const path of [`/classes/${mine[0].id}/attendance`, `/classes/${mine[0].id}/roster`]) {
      for (let i = 0; i < 4; i++) {
        const state = await stateWhenMarked(page, path);
        expect(state, `${path} when marked`).toEqual({ path: new URL(page.url()).pathname, h1: 1, loading: false });
      }
    }
  });
});
