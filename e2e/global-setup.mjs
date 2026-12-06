import { chromium } from '@playwright/test';
import { mkdir } from 'node:fs/promises';

// Signs in once per account through the real sign-in form and keeps the cookies for the tests.
export default async function globalSetup(config) {
  const base = config.projects[0].use.baseURL;
  const password = process.env.DEMO_PASSWORD;
  if (!password) throw new Error('Set DEMO_PASSWORD to the Seed:DemoPassword the server was started with.');
  await mkdir('.auth', { recursive: true });
  const browser = await chromium.launch();
  for (const user of ['admin', 'aina']) {
    const context = await browser.newContext({ locale: 'en-GB' });
    const page = await context.newPage();
    await page.goto(`${base}/login`);
    await page.getByLabel('User name').fill(user);
    await page.getByLabel('Password').fill(password);
    await Promise.all([
      page.waitForURL(u => !new URL(u).pathname.startsWith('/login')),
      page.getByRole('button', { name: 'Sign in' }).click(),
    ]);
    await context.storageState({ path: `.auth/${user}.json` });
    await context.close();
  }
  await browser.close();
}
