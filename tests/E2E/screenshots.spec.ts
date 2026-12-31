import { expect, test } from '@playwright/test';

// Not a check: renews the pictures in docs/images. Run it against a freshly seeded system with PSE_SCREENSHOTS=1.
test.skip(!process.env.PSE_SCREENSHOTS, 'only on request');
test.use({ viewport: { width: 1360, height: 900 }, deviceScaleFactor: 1.5 });

const pages: [file: string, person: string, path: string, ready: string, open?: string][] = [
  ['ledger', 'Olivia', '/ledger', 'Ledger'],
  ['payment', 'Mango Stall', '/payments', 'Payments', 'iced tea'],
  ['reconciliation', 'Olivia', '/reconciliation', 'Reconciliation'],
  ['settlement', 'Anan', '/settlement', 'Settlement'],
  ['operations', 'Olivia', '/operations', 'Operations'],
];
for (const [file, person, path, ready, open] of pages)
  test(file, async ({ page }) => {
    await page.goto('/');
    await page.getByRole('button', { name: new RegExp(`^${person}`) }).click();
    await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
    await page.goto(path);
    await expect(page.getByRole('heading', { name: ready, level: 1 })).toBeVisible();
    if (open) await page.getByRole('link', { name: open }).first().click();
    await page.evaluate(() => scrollTo(0, 0));
    await page.waitForTimeout(5000); // until the town has settled
    await page.screenshot({ path: `../../docs/images/${file}.png` });
  });
