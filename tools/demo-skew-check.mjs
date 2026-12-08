// Browser check of the demo's start-up right after a deploy (src/Tuisyen.Demo/wwwroot/js/boot.js), local or live.
// Usage: BASE=http://127.0.0.1:8787 node tools/demo-skew-check.mjs   (needs the playwright package)
// Plays an edge node that still has the previous version: the request for _framework/dotnet.<fingerprint>.js gets
// an older index.html (200, text/html), as Cloudflare's single-page fallback answers for a file it does not have.
//   1. once only  -> the demo reloads by itself once and reaches the sign-in page.
//   2. every time -> it reloads once, then shows the error bar and stops (no reload loop).
// Exits 1 on any failed step.
import { chromium } from 'playwright';

const base = (process.env.BASE ?? 'http://127.0.0.1:8787').replace(/\/$/, '');
const staleIndex = '<!DOCTYPE html><html lang="en"><head><title>tuisyen demo (previous version)</title></head><body></body></html>';
const problems = [];
const ok = (m) => console.log(`ok  ${m}`);
const isDotnetJs = (url) => /\/_framework\/dotnet\.[a-z0-9]+\.js$/.test(new URL(url).pathname);

async function scenario(staleTimes) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  let stale = 0, loads = 0;
  page.on('load', () => { loads += 1; });
  await page.route((url) => isDotnetJs(url.href), async (route) => {
    if (stale < staleTimes) {
      stale += 1;
      await route.fulfill({ status: 200, contentType: 'text/html', body: staleIndex });
    } else {
      await route.fallback();
    }
  });
  await page.goto(`${base}/`);
  return { context, page, stale: () => stale, loads: () => loads };
}

const browser = await chromium.launch();
try {
  // 1. One stale answer: one automatic reload, then the app starts.
  {
    const s = await scenario(1);
    await s.page.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor({ timeout: 60000 });
    if (s.stale() !== 1) problems.push(`scenario 1: expected 1 stale answer, got ${s.stale()}`);
    if (s.loads() !== 2) problems.push(`scenario 1: expected 2 page loads (one reload), got ${s.loads()}`);
    if (await s.page.locator('#blazor-error-ui').isVisible()) problems.push('scenario 1: error bar visible after a good start');
    const flag = await s.page.evaluate(() => sessionStorage.getItem('tuisyen-demo-boot-retry'));
    if (flag !== null) problems.push(`scenario 1: retry mark not cleared after a good start (${flag})`);
    ok(`stale dotnet.js once: ${s.loads()} loads, signed-in page reached`);
    await s.context.close();
  }
  // 2. Always stale: exactly one reload, then the error bar, and no more reloads.
  {
    const s = await scenario(1000);
    await s.page.locator('#blazor-error-ui').waitFor({ state: 'visible', timeout: 60000 });
    await s.page.waitForTimeout(5000); // longer than the reload delay: a loop would show here
    if (s.loads() !== 2) problems.push(`scenario 2: expected 2 page loads, got ${s.loads()}`);
    if (s.stale() !== 2) problems.push(`scenario 2: expected 2 stale answers, got ${s.stale()}`);
    ok(`stale dotnet.js every time: ${s.loads()} loads, error bar shown, no loop`);
    await s.context.close();
  }
  // 3. Nothing stale: no reload at all.
  {
    const s = await scenario(0);
    await s.page.getByRole('heading', { level: 1, name: 'Staff sign-in' }).waitFor({ timeout: 60000 });
    if (s.loads() !== 1) problems.push(`scenario 3: expected 1 page load, got ${s.loads()}`);
    ok(`normal start: ${s.loads()} load`);
    await s.context.close();
  }
} catch (e) {
  problems.push(String(e));
} finally {
  await browser.close();
}
if (problems.length) { console.log(problems.join('\n')); process.exit(1); }
console.log('demo-skew-check passed');
