import { expect, test, type Page } from '@playwright/test';

// Not a check: renews the pictures in docs/images. Run it against a freshly seeded system with PSE_SCREENSHOTS=1.
test.skip(!process.env.PSE_SCREENSHOTS, 'only on request');
test.use({ viewport: { width: 1360, height: 900 }, deviceScaleFactor: 1.5 });

const pages: [file: string, person: string, path: string, ready: string, open?: string][] = [
  ['ledger', 'Olivia', '/ledger', 'Ledger'],
  ['payment', 'Mango Stall', '/payments', 'Payments', 'first'],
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
    if (open) await page.getByRole('list', { name: 'Payments', exact: true }).getByRole('link').first().click();
    await page.evaluate(() => scrollTo(0, 0));
    await page.waitForTimeout(5000); // until the town has settled
    await page.screenshot({ path: `../../docs/images/${file}.png` });
  });

/** The till, in Thai, for the guide in docs/shop. */
test.describe('the till', () => {
  test.use({ locale: 'th-TH', timezoneId: 'Asia/Bangkok', viewport: { width: 1280, height: 800 } });
  const save = (page: Page, file: string) => page.screenshot({ path: `../../docs/images/shop/${file}.png` });

  test('open a shop', async ({ page }) => {
    await page.goto('/');
    await page.getByRole('button', { name: 'เปิดร้านของฉันเอง' }).click();
    await page.getByText('ผลไม้ ของหวาน').click();
    await page.waitForTimeout(4000);
    await save(page, 'open');
  });

  test('sell, show the code, hand out the receipt', async ({ page }) => {
    await page.goto('/');
    await page.getByRole('button', { name: /^Mango Stall/ }).click();
    const tiles = page.getByRole('list', { name: 'สินค้า', exact: true }).getByRole('button');
    await tiles.nth(0).click();
    await tiles.nth(0).click();
    await tiles.nth(1).click();
    await tiles.nth(4).click();
    await page.mouse.move(640, 790);
    await page.waitForTimeout(800);
    await save(page, 'sell');
    await page.locator('.till').getByRole('button', { name: 'พร้อมเพย์' }).click();
    await expect(page.locator('.till .show')).toBeVisible();
    await page.waitForTimeout(500);
    await save(page, 'promptpay');
    await page.locator('.till').getByRole('button', { name: 'เงินเข้าแล้ว' }).click();
    await expect(page.locator('.paper').first()).toBeVisible();
    await page.waitForTimeout(500);
    await page.locator('.paper').first().screenshot({ path: '../../docs/images/shop/receipt.png' });
    await page.goto('/money?days=30');
    await expect(page.locator('.columns')).toBeVisible();
    await page.waitForTimeout(4000);
    await save(page, 'money');
  });

  test('on a phone', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 800 });
    await page.goto('/');
    await page.getByRole('button', { name: /^Noodle Bar/ }).click();
    await page.getByRole('list', { name: 'สินค้า', exact: true }).getByRole('button').first().click();
    await page.waitForTimeout(800);
    await save(page, 'phone');
  });
});
