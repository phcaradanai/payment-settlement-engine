import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';

// A day in a small shop, the way its owner lives it: open it, sell, take a transfer, hand out a receipt, give money back, count the drawer.

const problems = new WeakMap<Page, string[]>();
const watch = (page: Page) => {
  const list: string[] = [];
  problems.set(page, list);
  page.on('console', m => m.type() === 'error' && !/status of 4\d\d/.test(m.text()) && list.push(m.text()));
  page.on('pageerror', e => list.push(e.message));
};
test.beforeEach(({ page }) => watch(page));
test.afterEach(({ page }) => expect(problems.get(page), 'browser errors').toEqual([]));

const stamp = () => randomUUID().slice(0, 13);
const password = `e2e ${stamp()} ${stamp()}`;
const till = (page: Page) => page.locator('.till');
const paper = (page: Page) => page.locator('.paper').first();
const tile = (page: Page, name: string) => page.getByRole('list', { name: 'Products', exact: true }).getByRole('button', { name: new RegExp(`^${name}`) });

/** A new shop with an empty till, through the three questions that everybody gets. */
async function openShop(page: Page, promptpay = '') {
  const id = stamp(), shop = `Stall ${id}`, login = `owner-${id}`;
  await page.goto('/');
  await page.getByRole('button', { name: 'Open a shop of my own' }).click();
  await expect(page.getByRole('button', { name: 'Continue' })).toBeInViewport(); // nobody has to look for the way on
  await expect(page.getByRole('button', { name: 'Continue' })).toBeDisabled();
  await page.getByText('Fruit and desserts').click();
  await page.getByRole('button', { name: 'Continue' }).click();
  await page.getByLabel('Name of the shop').fill(shop);
  await page.getByLabel(/^PromptPay number/).fill('081 234 567');
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.locator('.note.bad')).toContainText('10 digits'); // one is missing, and the field is still in sight
  await page.getByLabel(/^PromptPay number/).fill(promptpay);
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.locator('.note.bad')).toHaveCount(0);
  await page.getByLabel('Your name').fill('Noi');
  await page.getByLabel('Sign-in name').fill(login);
  await page.getByLabel('Password').fill('short');
  await page.getByRole('button', { name: 'Open my shop' }).click();
  await expect(page.getByLabel('Password')).toBeFocused(); // too short, and the browser says so
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Open my shop' }).click();
  await expect(page.getByRole('heading', { name: 'Getting started' })).toBeVisible();
  return { shop, login };
}
async function signIn(page: Page, login: string, secret = password) {
  await page.goto('/');
  await page.getByText('Sign in with a name and a password').click();
  await page.getByLabel('Sign-in name').fill(login);
  await page.getByLabel('Password').fill(secret);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

test('from an empty shop to a receipt: every step says what comes next', async ({ page }) => {
  const { shop, login } = await openShop(page);
  const steps = page.locator('.checklist li');
  await expect(steps.nth(1)).toHaveClass('now');
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await expect(tile(page, 'Mango sticky rice')).toBeVisible();
  await expect(steps.nth(2)).toHaveClass('now');

  // Without a number there is no QR code, and the page says where to enter it.
  await tile(page, 'Mango sticky rice').click();
  await expect(till(page).getByRole('button', { name: 'PromptPay' })).toBeDisabled();
  await till(page).getByRole('link', { name: 'enter your PromptPay number' }).click();
  await page.getByLabel(/PromptPay/).first().fill('081 234 5678');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Saved.')).toBeVisible();

  // The basket waited. Two pieces, a round discount, and more cash than needed.
  await page.getByRole('link', { name: 'Sell', exact: true }).click();
  await till(page).getByRole('button', { name: 'One Mango sticky rice more' }).click();
  const each = Number((await till(page).locator('.basket small').first().innerText()).replace(',', ''));
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByLabel('Another amount').fill('1000');
  await till(page).getByRole('button', { name: /^Give .* back$/ }).click();
  await expect(till(page).locator('.change')).toContainText((1000 - 2 * each).toFixed(2));
  await expect(paper(page)).toContainText(shop);
  await expect(paper(page)).toContainText('Mango sticky rice');
  await expect(paper(page)).toContainText('Simulated data. No real money.');
  const picture = page.waitForEvent('download');
  await till(page).getByRole('button', { name: 'Save as a picture' }).click();
  expect((await picture).suggestedFilename()).toMatch(/\.png$/);
  await page.getByRole('button', { name: 'Next customer' }).click();
  await expect(page.getByRole('heading', { name: 'Your shop is ready' })).toBeVisible();

  // The same shop is there after signing out, for whoever knows the password.
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, login);
  await page.getByRole('link', { name: 'Receipts', exact: true }).click();
  await expect(page.getByRole('list', { name: 'Receipts' }).getByRole('listitem')).toHaveCount(1);
});

test('a transfer counts when the shop has seen the money, not before', async ({ page }) => {
  await openShop(page, '0812345678');
  await page.getByRole('button', { name: 'Another price' }).click();
  await page.getByLabel('Price in baht').fill('45.50');
  await page.getByLabel('What is it?').fill('Coconut');
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  await till(page).getByRole('button', { name: 'PromptPay' }).click();
  await expect(till(page).getByRole('img', { name: 'PromptPay QR code for 45.50 baht' })).toBeVisible();
  await expect(till(page)).toContainText('Simulated data. No real money.');
  const sale = page.url();

  await page.getByRole('link', { name: 'Money', exact: true }).click();
  await expect(page.locator('.headline')).toContainText('0.00');
  await page.getByRole('link', { name: /One transfer nobody has confirmed/ }).click();
  await expect(page.getByRole('list', { name: 'Receipts' }).getByRole('listitem')).toHaveCount(1);

  await page.goto(sale);
  await till(page).getByRole('button', { name: 'The money has arrived' }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
  await page.getByRole('link', { name: 'Money', exact: true }).click();
  await expect(page.locator('.headline')).toContainText('45.50');

  // Given back in part. The shop hands it over itself, and its figures follow.
  await page.getByRole('link', { name: 'Receipts', exact: true }).click();
  await page.getByRole('list', { name: 'Receipts' }).getByRole('link', { name: /Coconut/ }).click();
  await page.getByRole('button', { name: 'Give money back' }).click();
  await page.getByLabel('Amount in baht').fill('5.50');
  await page.getByLabel('Why?').fill('Cracked');
  await page.getByRole('button', { name: 'Give 5.50 back' }).click();
  await expect(paper(page)).toContainText('5.50');
  await page.getByRole('link', { name: 'Money', exact: true }).click();
  await expect(page.locator('.headline')).toContainText('40.00');
});

test('a bill waits while a table is still eating', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: /^Noodle Bar/ }).click();
  const tiles = page.getByRole('list', { name: 'Products', exact: true }).getByRole('button');
  await tiles.first().click();
  await till(page).getByRole('button', { name: 'Keep for later' }).click();
  await page.getByLabel('Whose is it?').fill('Table 4');
  await page.getByRole('button', { name: 'Keep', exact: true }).click();
  await expect(till(page).locator('.basket')).toHaveCount(0);
  await page.reload();
  await till(page).getByRole('button', { name: /^Table 4/ }).click();
  await expect(till(page).locator('.basket li')).toHaveCount(1);
  // They order more, and stay Table 4.
  await tiles.nth(1).click();
  await expect(till(page).getByRole('heading', { name: 'Table 4' })).toBeVisible();
  await till(page).getByRole('button', { name: 'Keep for later' }).click();
  await expect(page.getByLabel('Whose is it?')).toHaveValue('Table 4');
  await page.getByRole('button', { name: 'Keep', exact: true }).click();
  await till(page).getByRole('button', { name: /^Table 4/ }).click();
  await expect(till(page).locator('.basket li')).toHaveCount(2);
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
});

test('a phone shows what waits: a kept bill, and a transfer that nobody has seen yet', async ({ page }) => {
  await openShop(page, '0812345678');
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await page.setViewportSize({ width: 375, height: 740 });
  const bar = page.getByRole('button', { name: /waiting/ });
  await expect(bar).toHaveCount(0);
  await tile(page, 'Mango sticky rice').click();
  await page.getByRole('button', { name: /Take payment$/ }).click();
  await till(page).getByRole('button', { name: 'Keep for later' }).click();
  await page.getByLabel('Whose is it?').fill('Table 4, the family next to the window');
  await page.getByRole('button', { name: 'Keep', exact: true }).click();
  await till(page).getByRole('button', { name: 'Close' }).click();
  await expect(bar).toContainText('One bill is waiting');

  // The next customer says that the transfer is on its way, and steps aside.
  await tile(page, 'Mango sticky rice').click();
  await page.getByRole('button', { name: /Take payment$/ }).click();
  await till(page).getByRole('button', { name: 'PromptPay' }).click();
  await till(page).getByRole('button', { name: 'Next customer' }).click();
  await expect(bar).toContainText('2 bills are waiting');
  await expect(bar).toBeInViewport();
  await bar.click();
  await expect(till(page).getByRole('button', { name: /^Table 4/ })).toBeVisible();
  expect(await page.locator('.kept strong').evaluateAll(all => all.filter(e => e.scrollWidth > e.clientWidth + 1).length), 'names that run over the time').toBe(0);
  await till(page).getByRole('link', { name: /Mango sticky rice/ }).click();
  await till(page).getByRole('button', { name: 'The money has arrived' }).click();
  await till(page).getByRole('button', { name: 'Next customer' }).click();
  await expect(bar).toContainText('One bill is waiting');
  await bar.click();
  await till(page).getByRole('button', { name: /^Table 4/ }).click();
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await till(page).getByRole('button', { name: 'Next customer' }).click();
  await expect(tile(page, 'Mango sticky rice')).toBeVisible();
  await expect(bar).toHaveCount(0);
});

test('a number is typed, also with Thai digits, and an emptied basket comes back', async ({ page }) => {
  await openShop(page);
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await tile(page, 'Mango sticky rice').click();
  const each = Number(await till(page).locator('.basket small').first().innerText());
  const pieces = till(page).getByLabel('How many Mango sticky rice?'), due = till(page).locator('.due strong');
  const baht = (n: number) => n.toLocaleString('en-US', { minimumFractionDigits: 2 });
  await pieces.fill('30');
  await expect(due).toHaveText(baht(30 * each));
  await till(page).getByRole('button', { name: 'One Mango sticky rice more' }).click();
  await expect(pieces).toHaveValue('31');
  await pieces.fill('๑๒');
  await expect(due).toHaveText(baht(12 * each));
  await pieces.fill('');
  await till(page).getByRole('button', { name: 'Give a discount' }).click();
  await expect(pieces).toHaveValue('12'); // nothing typed is no order
  await till(page).getByLabel('Discount').fill('๒๐');
  await expect(due).toHaveText(baht(12 * each - 20));

  await till(page).getByRole('button', { name: 'Empty it' }).click();
  await expect(till(page).locator('.basket')).toHaveCount(0);
  await till(page).getByRole('button', { name: 'Bring it back' }).click();
  await expect(due).toHaveText(baht(12 * each - 20));
  // Once the next customer has begun, the old basket is gone for good.
  await till(page).getByRole('button', { name: 'Empty it' }).click();
  await tile(page, 'Mango sticky rice').click();
  await expect(due).toHaveText(baht(each));
  await till(page).getByRole('button', { name: 'One Mango sticky rice less' }).click();
  await expect(till(page).getByRole('button', { name: 'Bring it back' })).toHaveCount(0);
});

test('while the list of people is still on its way, the sign-in page does not ask for a key', async ({ page }) => {
  let answer = () => {};
  const asked = new Promise<void>(go => { answer = go; });
  await page.route('**/v1/sandbox/personas', async route => { await asked; await route.continue(); });
  await page.goto('/');
  await expect(page.getByRole('status')).toContainText('Loading');
  await expect(page.getByLabel(/API key/)).toHaveCount(0);
  answer();
  await expect(page.getByRole('button', { name: /^Mango Stall/ })).toBeVisible();
  await expect(page.getByText('Sign in with an API key')).toBeVisible();
});

test('two tabs are one counter, and a discount leaves with its customer', async ({ page }) => {
  await openShop(page);
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await tile(page, 'Mango sticky rice').click();
  const other = await page.context().newPage();
  watch(other);
  await other.goto('/sell');
  await expect(till(other).locator('.basket li')).toHaveCount(1);
  await till(other).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(other).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(other).getByRole('heading', { name: 'Sold' })).toBeVisible();
  // The next customer comes to the first tab. Nobody is charged twice, and nobody is forgotten.
  await expect(till(page).locator('.basket')).toHaveCount(0);
  await tile(page, 'Mango sticky rice').click();
  const full = await till(page).locator('.due strong').innerText();
  await till(page).getByRole('button', { name: 'Give a discount' }).click();
  await till(page).getByLabel('Discount').fill('10%');
  await expect(till(page).locator('.due strong')).not.toHaveText(full);
  await till(page).getByRole('button', { name: 'Keep for later' }).click();
  await page.getByLabel('Whose is it?').fill('Table 7');
  await page.getByRole('button', { name: 'Keep', exact: true }).click();
  await till(page).getByRole('button', { name: /^Table 7/ }).click();
  await expect(till(page).getByLabel('Discount')).toHaveValue('10%'); // back with its basket, and in sight
  await till(page).getByRole('button', { name: 'One Mango sticky rice less' }).click();
  await tile(page, 'Mango sticky rice').click();
  await expect(till(page).locator('.due strong')).toHaveText(full);
  await expect(till(page).getByLabel('Discount')).toHaveCount(0);
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
  await page.getByRole('link', { name: 'Receipts', exact: true }).click();
  await expect(page.getByRole('list', { name: 'Receipts' }).getByRole('listitem')).toHaveCount(2);
  expect(problems.get(other)).toEqual([]);
});

test('when the answer to a sale gets lost, a person decides whether the changed basket is a new one', async ({ page }) => {
  await openShop(page);
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await tile(page, 'Mango sticky rice').click();
  await page.route('**/v1/shop/sales', async route => { await route.fetch(); await route.fulfill({ status: 408, json: { code: 'unreachable' } }); }, { times: 1 });
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).locator('.note.bad')).toBeVisible();
  await tile(page, 'Mango sticky rice').click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).getByRole('alert')).toContainText('paid for once already');
  await expect(till(page).locator('.basket li')).toHaveCount(1); // nothing was thrown away
  await till(page).getByRole('link', { name: 'Look at the receipts' }).click();
  await expect(page.getByRole('list', { name: 'Receipts' }).getByRole('listitem')).toHaveCount(1);
  await page.getByRole('link', { name: 'Sell', exact: true }).click();
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await till(page).getByRole('button', { name: 'It is a new sale' }).click();
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
  await page.getByRole('link', { name: 'Receipts', exact: true }).click();
  await expect(page.getByRole('list', { name: 'Receipts' }).getByRole('listitem')).toHaveCount(2);
});

test('paying another way keeps the price that was agreed, and waits until the first bill is cancelled', async ({ page }) => {
  await openShop(page, '0812345678');
  await page.getByRole('button', { name: 'Another price' }).click();
  await page.getByLabel('Price in baht').fill('100');
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  await till(page).getByRole('button', { name: 'Give a discount' }).click();
  await till(page).getByLabel('Discount').fill('12.50');
  await till(page).getByRole('button', { name: 'PromptPay' }).click();
  await expect(till(page).getByRole('heading', { name: 'Waiting for the transfer' })).toBeVisible();
  await page.route('**/cancel', route => route.fulfill({ status: 409, json: { code: 'illegal_transition' } }), { times: 1 });
  await till(page).getByRole('button', { name: 'Pay another way' }).click();
  await expect(till(page).locator('.note.bad')).toBeVisible();
  await expect(till(page).getByRole('heading', { name: 'Waiting for the transfer' })).toBeVisible();
  await till(page).getByRole('button', { name: 'Pay another way' }).click();
  await expect(till(page).locator('.due strong')).toHaveText('87.50');
  await expect(till(page).getByLabel('Discount')).toHaveValue('12.5');
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: 'Exactly 87.50' }).click();
  await expect(paper(page)).toContainText('87.50');
});

test('what hands over the shop or its transfers asks for the password again', async ({ page }) => {
  await openShop(page, '0812345678');
  await page.goto('/settings/payments');
  await expect(page.getByLabel(/^Your own password/)).toHaveCount(0);
  await page.getByLabel('Your PromptPay number').fill('0899999999');
  await page.getByLabel(/^Your own password/).fill('a guess');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.note.bad')).toHaveText('This is not your own password.');
  await page.getByLabel(/^Your own password/).fill(password);
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(/^Saved\./)).toBeVisible();
  await expect(page.getByLabel(/^Your own password/)).toHaveCount(0);

  await page.goto('/settings/people');
  await page.getByRole('button', { name: 'Add a person' }).click();
  const form = page.locator('form').filter({ has: page.getByLabel('Sign-in name') });
  await form.getByLabel('Name', { exact: true }).fill('Dao');
  await form.getByLabel('Sign-in name').fill(`dao-${stamp()}`);
  await form.getByLabel(/^Password/).fill(`dao ${stamp()} ${stamp()}`);
  await form.getByText('Everything, like you').click();
  await form.getByLabel('Your own password').fill(password);
  await form.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByText(/^Dao can sign in now/)).toBeVisible();
  const dao = page.getByRole('list', { name: 'Who may sign in' }).getByRole('listitem').filter({ hasText: 'Dao' });
  await dao.getByRole('button', { name: 'Lock out' }).click();
  await dao.getByRole('button', { name: 'Let in again' }).click();
  await dao.getByLabel('Your own password').fill(password);
  await dao.getByRole('button', { name: 'Let in again' }).click();
  await expect(dao.getByRole('button', { name: 'Lock out' })).toBeVisible();
});

test('a customer pays on their own phone, and keeps the receipt', async ({ page, browser }) => {
  await page.goto('/');
  await page.getByRole('button', { name: /^Mango Stall/ }).click();
  await page.getByRole('list', { name: 'Products', exact: true }).getByRole('button').first().click();
  await till(page).getByRole('button', { name: 'Card' }).click();
  await till(page).getByRole('button', { name: /^Send a link/ }).click();
  await expect(till(page).getByRole('img', { name: 'Address of the bill' })).toBeVisible();
  const id = page.url().split('/').pop()!;
  const key = await page.evaluate(() => JSON.parse(sessionStorage.getItem('pse-session')!).token as string);
  const { sale } = await (await page.request.get(`/v1/shop/sales/${id}`, { headers: { authorization: `Bearer ${key}` } })).json();

  const phone = await (await browser.newContext({ viewport: { width: 390, height: 800 }, locale: 'en-US', timezoneId: 'UTC' })).newPage();
  watch(phone);
  await phone.goto(`/r/${sale.token}`);
  await expect(paper(phone)).toContainText('Mango Stall');
  await phone.getByRole('button', { name: /with a simulated card$/ }).click();
  await expect(paper(phone)).toContainText('Receipt', { timeout: 20_000 });
  await expect(phone.getByRole('button', { name: /with a simulated card$/ })).toHaveCount(0);
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
  await phone.goto('/r/not-a-receipt');
  await expect(phone.getByRole('heading', { name: 'There is no receipt here' })).toBeVisible();
  expect(problems.get(phone)).toEqual([]);
  await phone.context().close();
});

test('a cashier sells and counts, and sees nothing that belongs to the owner', async ({ page }) => {
  const { login } = await openShop(page);
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await expect(tile(page, 'Mango sticky rice')).toBeVisible();
  await page.getByRole('link', { name: 'Settings', exact: true }).click();
  await page.getByRole('link', { name: 'People' }).click();
  const helper = `helper-${stamp()}`, theirs = `help ${stamp()} ${stamp()}`;
  await page.getByRole('button', { name: 'Add a person' }).click();
  const form = page.locator('form').filter({ has: page.getByLabel('Sign-in name') });
  await form.getByLabel('Name', { exact: true }).fill('Lek');
  await form.getByLabel('Sign-in name').fill(helper);
  await form.getByLabel('Password').fill(theirs);
  await form.getByRole('button', { name: 'Add' }).click();
  await expect(page.getByText('Lek').first()).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();

  await signIn(page, helper, theirs);
  await expect(page.getByRole('navigation', { name: 'Sections' }).getByRole('link')).toHaveText(['Sell', 'Receipts', 'Cash drawer']);
  await page.getByRole('link', { name: 'Cash drawer' }).click();
  await page.getByLabel('How much change is in the drawer?').fill('500');
  await page.getByRole('button', { name: 'Open the drawer' }).click();
  await page.getByRole('link', { name: 'Sell', exact: true }).click();
  await tile(page, 'Mango sticky rice').click();
  const price = Number((await till(page).locator('.basket small').first().innerText()).replace(',', ''));
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: /^Exactly/ }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();

  // Ten baht are missing. What should be there is told after the counting, not before.
  await page.getByRole('link', { name: 'Cash drawer' }).click();
  await page.getByText('Put cash in or take it out').click();
  await page.getByLabel('Amount in baht').fill('60');
  await page.getByLabel('What for?').fill('Ice');
  await page.getByRole('button', { name: 'Take out' }).click();
  await expect(page.locator('.moves')).toContainText('Ice');
  await expect(page.getByRole('button', { name: 'Close the drawer' })).toBeVisible();
  await expect(page.getByText('Should be in the drawer')).toHaveCount(0);
  await page.getByLabel('How much is in it now?').fill(String(500 + price - 60 - 10));
  await page.getByRole('button', { name: 'Close the drawer' }).click();
  await expect(page.locator('.slip .total').first()).toContainText('−10.00');

  await page.goto('/money');
  await expect(page.getByRole('heading', { name: 'Sell', level: 1 })).toBeVisible();

  // The owner sees who took what out, long after the drawer was closed.
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, login);
  await page.goto('/drawer');
  await expect(page.getByRole('list', { name: 'Earlier days' })).toContainText('10.00 missing');
  await expect(page.locator('.moves li')).toContainText(['Ice−60.00Lek']);
});

test('a product gets a price and a picture, and an old receipt keeps the old price', async ({ page }) => {
  await openShop(page);
  await page.getByRole('button', { name: 'Add my products' }).click();
  await page.getByRole('textbox', { name: 'Name' }).fill('Grandmother’s cake');
  await page.getByLabel('Price in baht').fill('60');
  await page.locator('.drawings button').first().click();
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(page.getByText(/is on the selling page/)).toBeVisible();
  await page.getByRole('link', { name: 'Sell', exact: true }).click();
  await tile(page, 'Grandmother’s cake').click();
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await till(page).getByRole('button', { name: 'Exactly 60.00' }).click();
  await expect(paper(page)).toContainText('60.00');
  const sale = page.url().split('/').pop();
  await page.getByRole('link', { name: 'Products', exact: true }).click();
  await tile(page, 'Grandmother’s cake').click();
  await page.getByLabel('Price in baht').fill('75');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(tile(page, 'Grandmother’s cake')).toContainText('75.00');
  await page.goto(`/sales/${sale}`);
  await expect(paper(page)).toContainText('60.00');
});

/** Whatever stands beyond the right edge, except in a row that is meant to be pushed sideways. A sheet over the page can be cut off although the page itself is not. */
const cutOff = (page: Page) => page.evaluate(() => [...document.querySelectorAll<HTMLElement>('body *')].filter(e => {
  if (!e.checkVisibility({ visibilityProperty: true, opacityProperty: true }) || e.getBoundingClientRect().right <= innerWidth + 1 || e.closest('.scene, .hidden, svg')) return false;
  for (let a = e.parentElement; a; a = a.parentElement) if (a.scrollWidth > a.clientWidth + 1 && a.clientWidth <= innerWidth && ['auto', 'scroll', 'hidden', 'clip'].includes(getComputedStyle(a).overflowX)) return false;
  return true;
}).map(e => `${e.tagName}.${e.className} ${e.textContent!.slice(0, 30)}`).slice(0, 5));

for (const width of [320, 375, 412]) test(`selling fits a phone that is ${width} wide, from the basket to the receipt`, async ({ page }) => {
  await openShop(page, '0812345678');
  await page.setViewportSize({ width, height: 700 });
  await page.getByRole('button', { name: 'Start with examples and change them' }).click();
  await tile(page, 'Mango sticky rice').click();
  await page.getByRole('button', { name: /Take payment$/ }).click();
  await till(page).getByRole('button', { name: 'Give a discount' }).click();
  await till(page).getByLabel('Discount').fill('10%');
  expect(await cutOff(page), 'the basket').toEqual([]);
  await till(page).getByRole('button', { name: 'Cash', exact: true }).click();
  await expect(till(page).getByRole('button', { name: /^Exactly/ })).toBeVisible();
  expect(await cutOff(page), 'the cash').toEqual([]);
  await till(page).getByRole('button', { name: 'Back' }).click();
  await till(page).getByRole('button', { name: 'PromptPay' }).click();
  await expect(till(page).getByRole('heading', { name: 'Waiting for the transfer' })).toBeVisible();
  expect(await cutOff(page), 'the QR code').toEqual([]);
  await till(page).getByRole('button', { name: 'The money has arrived' }).click();
  await expect(till(page).getByRole('heading', { name: 'Sold' })).toBeVisible();
  expect(await cutOff(page), 'the receipt').toEqual([]);
  for (const path of ['/sales', '/products', '/money', '/drawer', '/settings/shop', '/settings/payments', '/settings/people', '/settings/help']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await page.waitForTimeout(300);
    expect(await cutOff(page), path).toEqual([]);
  }
});

test('every page of a shop fits a phone, and the button to take money is always there', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 740 });
  await page.goto('/');
  await page.getByRole('button', { name: /^Noodle Bar/ }).click();
  for (const name of ['Receipts', 'Products', 'Money', 'Settings', 'Sell']) {
    await page.getByRole('link', { name, exact: true }).click();
    await expect(page.getByRole('heading', { name, level: 1 })).toBeInViewport();
    await page.waitForTimeout(400);
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${name} scrolls sideways`).toBeLessThanOrEqual(0);
  }
  await page.getByRole('list', { name: 'Products', exact: true }).getByRole('button').first().click();
  await expect(page.getByRole('button', { name: /Take payment$/ })).toBeInViewport();
  await page.getByRole('button', { name: /Take payment$/ }).click();
  await expect(till(page).getByRole('button', { name: 'Cash', exact: true })).toBeInViewport();
});

test.describe('in Thailand', () => {
  test.use({ locale: 'th-TH', timezoneId: 'Asia/Bangkok' });

  /** Words in Latin letters on the page. Names of people, brands, codes and what a shop typed itself may be there. */
  const foreign = (page: Page) => page.evaluate(() => {
    const mine = /noi-\w+|PromptPay|LINE|Excel|CSV|QR|PIN|API|URL|ID|Docker|Desktop|ZIP|USB|Mac|English|EN\b|open-shop\.\w+|shop-files|backups|https?:\S+|webhook|whsec_\S+|Stripe|SCB|PNG|SMS/g;
    const seen: string[] = [];
    const walk = document.createTreeWalker(document.querySelector('main')!, NodeFilter.SHOW_TEXT);
    while (walk.nextNode()) {
      const e = walk.currentNode.parentElement!;
      if (e.closest('[hidden], .hidden, script, style, code, input, .brand') || !e.checkVisibility()) continue;
      const text = walk.currentNode.textContent!.replace(mine, '');
      if (/[A-Za-z]{3,}/.test(text)) seen.push(text.trim());
    }
    return seen;
  });

  test('the shop speaks Thai from the first page, and English is one press away', async ({ page }) => {
    await page.goto('/');
    await expect(page.locator('html')).toHaveAttribute('lang', 'th');
    await page.getByRole('button', { name: 'เปิดร้านของฉันเอง' }).click();
    expect(await foreign(page), 'which kind of shop').toEqual([]);
    await page.getByText('ผลไม้ ของหวาน').click();
    await page.getByRole('button', { name: 'ต่อไป' }).click();
    await page.getByLabel('ชื่อร้าน').fill('มะม่วงป้าน้อย');
    await page.getByLabel(/^เลขพร้อมเพย์/).fill('0812345678');
    expect(await foreign(page), 'the name of the shop').toEqual([]);
    await page.getByRole('button', { name: 'ต่อไป' }).click();
    await page.getByLabel('ชื่อของคุณ').fill('น้อย');
    await page.getByLabel('ชื่อสำหรับเข้าระบบ').fill(`noi-${stamp()}`);
    await page.getByLabel('รหัสผ่าน').fill(password);
    expect(await foreign(page), 'the owner').toEqual([]);
    await page.getByRole('button', { name: 'เปิดร้าน', exact: true }).click();
    await page.getByRole('button', { name: 'ใส่ตัวอย่างให้ แล้วค่อยแก้' }).click();
    await page.getByRole('button', { name: /^ข้าวเหนียวมะม่วง/ }).click();
    expect(await foreign(page), 'the basket').toEqual([]);
    await till(page).getByRole('button', { name: 'เงินสด', exact: true }).click();
    expect(await foreign(page), 'cash').toEqual([]);
    await till(page).getByRole('button', { name: /^พอดี/ }).click();
    await expect(paper(page)).toContainText('มะม่วงป้าน้อย');
    expect(await foreign(page), 'the receipt').toEqual([]);
    for (const path of ['/sales', '/products', '/products?new=1', '/money', '/drawer', '/settings/shop', '/settings/payments', '/settings/people', '/settings/help']) {
      await page.goto(path);
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
      await page.waitForTimeout(500);
      await page.evaluate(() => document.querySelectorAll('details').forEach(d => { d.open = true; }));
      expect(await foreign(page), path).toEqual([]);
    }
    await page.getByRole('button', { name: 'Switch to English' }).click();
    await expect(page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible();
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible();
  });

  test('a refusal is explained in Thai too', async ({ page }) => {
    await page.goto('/');
    await page.getByText('เข้าสู่ระบบด้วยชื่อและรหัสผ่าน').click();
    await page.getByLabel('ชื่อสำหรับเข้าระบบ').fill('nobody-here');
    await page.getByLabel('รหัสผ่าน').fill('wrong');
    await page.getByRole('button', { name: 'เข้าสู่ระบบ', exact: true }).click();
    const note = page.locator('.note.bad');
    await expect(note).toBeVisible();
    await expect(note).not.toHaveText(/[A-Za-z]{3,}/);
  });
});
