// Shared by the tools/ui-check*.mjs scripts: a new browser context signed in through the real sign-in form.
// The app must run with the demo seed and Seed:DemoPassword (e.g. Seed__DemoPassword=...); pass the same value
// as DEMO_PASSWORD. TUISYEN_USER picks the account (default admin; teachers are aina, boon, chandra, dewi, ezra).
export async function newSignedInPage(browser, base, options, user = process.env.TUISYEN_USER ?? 'admin') {
  const password = process.env.DEMO_PASSWORD;
  if (!password) throw new Error('Set DEMO_PASSWORD to the Seed:DemoPassword the app was started with.');
  const context = await browser.newContext(options);
  const page = await context.newPage();
  await page.goto(`${base}/login`);
  await page.getByLabel('User name').fill(user);
  await page.getByLabel('Password').fill(password);
  await Promise.all([
    page.waitForURL(u => !new URL(u).pathname.startsWith('/login')),
    page.getByRole('button', { name: 'Sign in' }).click(),
  ]);
  return page;
}
