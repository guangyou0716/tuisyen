// Roster CSV download in a real browser: the link is a plain download (Blazor does not swallow it), the file comes
// in the page's language with a byte-order mark, and teachers get neither the link nor the file.
import { test, expect } from '@playwright/test';
import { asAdmin, asTeacher, classId, open } from './support.mjs';
import { readFile } from 'node:fs/promises';

async function download(page, name) {
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('link', { name }).click()]);
  const bytes = await readFile(await file.path());
  return { name: file.suggestedFilename(), bytes, lines: bytes.subarray(3).toString('utf8').split('\r\n') };
}

test.describe('front desk', () => {
  test.use(asAdmin);

  test('downloads the roster as CSV in English, then in Bahasa Melayu', async ({ page }) => {
    const id = await classId(page.request, 'Form 4 Add Maths');
    await open(page, `/classes/${id}/roster`);

    const en = await download(page, 'Download CSV');
    expect(en.name).toMatch(new RegExp(`^roster-class-${id}-\\d{4}-\\d{2}-\\d{2}\\.csv$`));
    expect([...en.bytes.subarray(0, 3)]).toEqual([0xef, 0xbb, 0xbf]);
    expect(en.lines[0]).toBe('Status,Queue position,Student,School year,Guardian,Joined (MYT),Answer by (MYT)');
    expect(en.lines.filter(l => l.startsWith('Enrolled,')).length).toBeGreaterThan(0);
    expect(en.lines.at(-1)).toBe('');
    await expect(page).toHaveURL(new RegExp(`/classes/${id}/roster$`)); // still on the page

    await page.getByRole('button', { name: 'BM', exact: true }).click();
    await expect(page.locator('html')).toHaveAttribute('lang', 'ms');
    const ms = await download(page, 'Muat turun CSV');
    expect(ms.lines[0]).toBe('Status tempat,Kedudukan giliran,Pelajar,Tahun persekolahan,Penjaga,Masuk senarai (MYT),Jawab sebelum (MYT)');
    await page.getByRole('button', { name: 'EN', exact: true }).click();
  });
});

test.describe('teacher', () => {
  test.use(asTeacher);

  test('sees no download link and is refused the file', async ({ page }) => {
    const mine = await (await page.request.get('/api/classes')).json();
    await open(page, `/classes/${mine[0].id}/roster`);
    await expect(page.getByRole('link', { name: 'Download CSV' })).toHaveCount(0);
    expect((await page.request.get(`/api/classes/${mine[0].id}/roster.csv`)).status()).toBe(403);
  });
});
