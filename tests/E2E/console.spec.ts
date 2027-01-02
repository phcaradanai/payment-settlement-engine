import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';

// One test per screen a person works in. Money rules are covered by the .NET suites; these check that the console tells the truth about them.

const problems = new WeakMap<Page, string[]>();
test.beforeEach(({ page }) => {
  const list: string[] = [];
  problems.set(page, list);
  page.on('console', m => m.type() === 'error' && !/status of 4\d\d/.test(m.text()) && list.push(m.text()));
  page.on('pageerror', e => list.push(e.message));
});
test.afterEach(({ page }) => expect(problems.get(page), 'browser errors').toEqual([]));

async function signIn(page: Page, name: string) {
  await page.goto('/');
  await page.getByRole('button', { name: new RegExp(`^${name}`) }).click();
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
}

/** The programmers' pages of a shop. They stand behind its settings, out of the way of whoever sells. */
async function forProgrammers(page: Page, what: 'Payments' | 'Notifications') {
  await page.getByRole('link', { name: 'Settings', exact: true }).click();
  await page.getByRole('link', { name: 'For programmers' }).click();
  await list(page, 'For programmers').getByRole('link', { name: what }).click();
  await expect(page.getByRole('heading', { name: what, level: 1 })).toBeVisible();
}

async function pay(page: Page, reference: string, amount: string, scenario = 'answer normally') {
  if (!new URL(page.url()).pathname.startsWith('/payments')) await forProgrammers(page, 'Payments');
  await page.getByLabel('Order reference').fill(reference);
  await page.getByRole('textbox', { name: 'Amount in baht', exact: true }).fill(amount);
  await page.getByLabel('The simulated provider should').selectOption({ label: scenario });
  await page.getByRole('button', { name: 'Create payment' }).click();
  await expect(page.getByRole('heading', { name: reference })).toBeVisible();
}
const detail = (page: Page) => page.locator('.detail');
/** Picks one of a few, the way a person does: by pressing its name. */
async function choose(page: Page, group: string, name: string) {
  const all = page.getByRole('group', { name: group, exact: true });
  await all.getByText(name, { exact: true }).click();
  await expect(all.getByRole('radio', { name, exact: true })).toBeChecked();
}
const list = (page: Page, name: string) => page.getByRole('list', { name, exact: true });
const unique = (name: string) => `${name} ${randomUUID().slice(0, 13)}`;

test('a merchant takes a payment and refunds part of it, and only legal buttons are offered', async ({ page }) => {
  await signIn(page, 'Mango Stall');
  await pay(page, unique('e2e happy'), '1,250.50');
  await expect(detail(page).getByRole('button', { name: /Capture/ })).toHaveCount(0);
  await page.getByRole('button', { name: 'Authorize' }).click();
  await expect(detail(page).getByRole('button', { name: 'Authorize' })).toHaveCount(0);
  await page.getByRole('button', { name: 'Capture 1,250.50' }).click();
  await expect(detail(page).getByText('You receive')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Void' })).toHaveCount(0);
  await page.getByLabel('Refund amount in baht').fill('250.50');
  await page.getByRole('button', { name: 'Refund', exact: true }).click();
  await expect(detail(page).getByText('−250.50')).toBeVisible();
  await expect(detail(page).getByText('970.00')).toBeVisible(); // 1,000.00 kept, minus 3 %
  await page.getByLabel('Refund amount in baht').fill('1000.01');
  await page.getByRole('button', { name: 'Refund', exact: true }).click();
  await expect(detail(page).getByRole('status')).toContainText('That is more than the customer paid.');
  await expect(detail(page).getByText('970.00')).toBeVisible();
});

test('a capture whose reply never came is shown as unconfirmed and finishes by itself', async ({ page }) => {
  await signIn(page, 'Noodle Bar');
  await pay(page, unique('e2e timeout'), '80', 'capture, but answer too late');
  await page.getByRole('button', { name: 'Authorize' }).click();
  await page.getByRole('button', { name: /^Capture/ }).click();
  await expect(detail(page).getByText('Outcome unknown')).toBeVisible();
  await expect(page.getByText('The provider has not confirmed yet')).toBeVisible();
  await expect(detail(page).getByText('You receive')).toBeVisible({ timeout: 25_000 });
  await expect(list(page, 'Provider calls').getByRole('listitem').filter({ hasText: /^Capture/ })).toHaveCount(1);
});

test('the ledger leads from an account to a journal to its payment', async ({ page }) => {
  await signIn(page, 'Aim');
  await expect(page.getByText('The books balance')).toBeVisible();
  await choose(page, 'Kind of journal', 'Capture');
  await page.locator('.journals').getByRole('link', { name: 'Open payment' }).first().click();
  await expect(page).toHaveURL(/\/payments\/.+/);
  await expect(detail(page).getByText('Merchant receives')).toBeVisible();
  await detail(page).getByRole('link', { name: 'Provider clearing' }).first().click();
  await expect(page.getByRole('heading', { name: 'Provider clearing' })).toBeVisible();
  await expect(list(page, 'Entries of Provider clearing').getByRole('listitem').first()).toBeVisible();
  // An auditor reads everything and is offered nothing that changes it.
  await expect(page.getByRole('button', { name: 'Propose correction' })).toHaveCount(0);
});

async function capture(page: Page, merchant: string, times: number) {
  await signIn(page, merchant);
  let order = '';
  for (let i = 0; i < times; i++) {
    order = unique('e2e settle');
    await pay(page, order, '300');
    await page.getByRole('button', { name: 'Authorize' }).click();
    await page.getByRole('button', { name: /^Capture/ }).click();
    await expect(detail(page).getByText('You receive')).toBeVisible();
    await expect(detail(page).getByText('The provider holds the money.')).toBeVisible();
  }
  await page.getByRole('button', { name: 'Sign out' }).click();
  return order;
}
/** With this many shops there is a list to choose from. Each name is followed by what can be paid. */
async function forShop(page: Page, name: string) {
  const all = page.getByRole('combobox', { name: 'Merchant' });
  await all.selectOption(await all.getByRole('option', { name: new RegExp(`^${name}`) }).getAttribute('value'));
}
async function importStatement(page: Page, quality: string) {
  await page.getByRole('link', { name: 'Reconciliation' }).click();
  await page.getByLabel('From the simulated provider').selectOption({ label: quality });
  await page.getByRole('button', { name: 'Get statement' }).click();
  await page.getByRole('button', { name: 'Import statement' }).click();
  await expect(page.getByText(/lines matched\. \d+ new cases/)).toBeVisible();
}

test('a confirmed payment is settled by two people; a statement with mistakes becomes cases that need a reason', async ({ page }) => {
  test.setTimeout(90_000);
  const order = await capture(page, 'Mango Stall', 1);
  await signIn(page, 'Olivia');
  await importStatement(page, 'a correct statement');
  await page.getByRole('link', { name: 'Settlement', exact: true }).click();
  await forShop(page, 'Mango Stall');
  await page.getByRole('button', { name: /^Prepare \d/ }).click();
  await expect(page).toHaveURL(/\/settlement\/.+/);
  await expect(detail(page).getByText('Waiting for approval')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Approve/ })).toHaveCount(0); // not by the person who prepared it
  const batch = page.url();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, 'Anan');
  await page.goto(batch);
  await page.getByRole('button', { name: /^Approve/ }).click();
  await expect(page.getByText('The payout is confirmed and booked.')).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();

  // The shop sees that its money has come. It can still refund, and is told where that money will come from.
  await signIn(page, 'Mango Stall');
  await forProgrammers(page, 'Payments');
  await page.getByRole('link', { name: order }).click();
  await expect(detail(page).getByText(/^Paid out on/)).toBeVisible();
  await expect(detail(page).getByText('A refund is taken from your next payout.')).toBeVisible();
  await page.getByLabel('Refund amount in baht').fill('100');
  await detail(page).getByRole('button', { name: 'Refund', exact: true }).click();
  await expect(detail(page).getByText('97.00 was refunded after that and is taken from a later payout.')).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();

  // A statement lists what no earlier one did. This one takes that refund, so that the mistakes below are planted in payments.
  await signIn(page, 'Olivia');
  await importStatement(page, 'a correct statement');
  await page.getByRole('button', { name: 'Sign out' }).click();
  await capture(page, 'Noodle Bar', 3); // the first planted mistake leaves a line out, so one would give an empty file
  await signIn(page, 'Olivia');
  await importStatement(page, 'a statement with 6 mistakes');
  const newest = page.locator('.cases > ol > li').filter({ hasNotText: 'The amounts differ' }).first(); // that one is for later
  await newest.getByRole('button', { name: 'Resolve' }).click();
  await newest.getByRole('button', { name: 'Resolve' }).click();
  await expect(newest.getByLabel(/Reason/)).toBeFocused(); // no reason, no resolution
  const reason = unique('Provider confirmed the correction');
  await newest.getByLabel(/Reason/).fill(reason);
  await newest.getByRole('button', { name: 'Resolve' }).click();
  await choose(page, 'Cases to show', 'Resolved');
  await expect(page.getByText(reason)).toBeVisible();

  // For another payment the bank did receive the money. A correction that names the case says so, and someone else approves it.
  await choose(page, 'Cases to show', 'Open');
  await page.locator('.cases > ol > li').filter({ hasText: 'The amounts differ' }).first().getByRole('link', { name: 'Propose a correction' }).click();
  await expect(page.getByText(/For the case about/)).toBeInViewport();
  // The form offers what the statement says. The bank has the full amount, so nothing is left for our fees to bear.
  const arrived = page.locator('form').filter({ has: page.getByLabel('Arrived in the bank, in baht') });
  await expect(arrived.getByText(/ Fee revenue /)).toBeVisible();
  const full = (await arrived.getByText(/^Credit Provider clearing/).innerText()).replace('Credit Provider clearing ', '');
  await page.getByLabel('Arrived in the bank, in baht').fill(full);
  await expect(arrived.getByText(`Debit Bank clearing ${full}`)).toBeVisible();
  await expect(arrived.getByText(/ Fee revenue /)).toHaveCount(0);
  const why = unique('The bank account shows all of it');
  await page.getByRole('textbox', { name: 'Reason' }).fill(why);
  await page.getByRole('button', { name: 'Propose correction' }).click();
  await expect(page.getByText('Someone else has to approve it.')).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, 'Anan');
  await page.getByRole('link', { name: 'Ledger' }).click();
  const correction = list(page, 'Corrections').getByRole('listitem').filter({ hasText: why });
  await expect(correction.getByText('Look at the bank account first.')).toBeVisible();
  await correction.getByRole('button', { name: 'Approve' }).click();
  await expect(correction.getByText('Posted')).toBeVisible();
  await correction.getByRole('link', { name: 'Case' }).click();
  await expect(page.getByText('A correction for this was approved and posted. Its money now counts as received.')).toBeVisible();
  await expect(page.locator('.cases > ol > li')).toHaveCount(1);
  await page.getByRole('link', { name: 'Open payment' }).click();
  await expect(page.getByText(/The money for this payment arrived/)).toBeVisible();
});

test('a payment is found by its order, and the filter survives opening it, a reload and a new sign-in', async ({ page }) => {
  await signIn(page, 'Mango Stall');
  const order = unique('E2E find');
  await pay(page, `${order} a`, '10');
  await pay(page, `${order} b`, '20');
  await page.getByLabel('Order starts with').fill(order.toLowerCase());
  const rows = list(page, 'Payments').getByRole('listitem');
  await expect(rows).toHaveCount(2);
  await page.getByRole('link', { name: `${order} a` }).click();
  await expect(page.getByRole('heading', { name: `${order} a` })).toBeVisible();
  await expect(rows).toHaveCount(2);
  const address = page.url();
  await page.reload();
  await expect(rows).toHaveCount(2);

  await page.evaluate(() => sessionStorage.clear());
  await page.goto(address);
  await page.getByRole('button', { name: /^Mango Stall/ }).click();
  await expect(page.getByRole('heading', { name: `${order} a` })).toBeVisible();

  // Voided before it was authorized: the journey must not claim an authorization that never happened.
  await page.getByRole('button', { name: 'Void' }).click();
  await expect(detail(page).getByText('Voided before any money moved.')).toBeVisible();
  await expect(detail(page).getByRole('list', { name: 'How far the money has come' }).getByRole('listitem').nth(1)).toHaveText('Authorized, stopped here');

  await page.getByLabel('Order starts with').fill(`${order} nothing`);
  await page.getByRole('button', { name: 'Show all of them' }).click();
  await expect(page.getByLabel('Order starts with')).toHaveValue('');
  await expect(rows.nth(3)).toBeVisible();
});

test('a number that needs attention leads to the rows behind it', async ({ page }) => {
  test.setTimeout(150_000);
  // The bookshop's receiver always fails. After seeding, its notifications need about a minute to use up their tries.
  await signIn(page, 'Olivia');
  await page.getByRole('link', { name: 'Operations' }).click();
  await expect(page.getByRole('listitem').filter({ hasText: 'Notifications that gave up' }).locator('strong')).toHaveText(/^([2-9]|\d\d+)$/, { timeout: 120_000 });
  await page.getByRole('link', { name: 'Notifications that gave up' }).click();
  await expect(page.getByRole('heading', { name: 'Merchant notifications' })).toBeInViewport();
  const rows = page.getByRole('region', { name: 'Merchant notifications' }).getByRole('row');
  await expect(rows.nth(1)).toContainText('Gave up');
  await expect(rows.filter({ hasText: 'Delivered' })).toHaveCount(0);
  await expect(rows.nth(1).getByRole('button', { name: 'Send again' })).toBeEnabled();
  await page.getByRole('button', { name: /^Send all \d+ again$/ }).click();
  await expect(page.getByText(/queued again/)).toBeVisible();
});

test('revoking a key asks for a reason first', async ({ page }) => {
  await signIn(page, 'Olivia');
  await page.getByRole('link', { name: 'Operations' }).click();
  await expect(page.getByText('Each number leads to what is behind it.').or(page.getByText('Nothing needs you right now.'))).toBeVisible();
  await page.getByRole('link', { name: 'Merchants' }).click();
  await page.getByRole('combobox', { name: /^Merchant/ }).selectOption({ label: 'Quiet Bookshop' });
  // Rotation and revocation themselves are tested in tests/Integration. Here they would retire the demo sign-in.
  await expect(page.getByRole('button', { name: 'Issue new key' })).toBeEnabled();
  await page.getByRole('region', { name: 'API keys' }).getByRole('button', { name: 'Revoke now' }).first().click();
  await expect(page.getByLabel(/Reason/)).toBeFocused();
  await page.getByRole('button', { name: 'Keep as is' }).click();
});

test('an approver decides how much a merchant may owe, and an operator only reads it', async ({ page }) => {
  const at = async (name: string) => {
    await signIn(page, name);
    await page.getByRole('link', { name: 'Operations' }).click();
    await page.getByRole('link', { name: 'Merchants' }).click();
    await page.getByRole('combobox', { name: /^Merchant/ }).selectOption({ label: 'Noodle Bar' });
  };
  await at('Anan');
  await page.getByLabel('Limit in baht').fill('4,321.50');
  await page.getByRole('textbox', { name: 'Reason' }).fill('Agreed for the new year');
  await page.getByRole('button', { name: 'Change the limit' }).click();
  await expect(page.getByText('The new limit applies from now on.')).toBeVisible();
  await expect(page.getByRole('definition').filter({ hasText: '4,321.50' })).toBeVisible();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await at('Olivia');
  await expect(page.getByRole('definition').filter({ hasText: '4,321.50' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Change the limit' })).toHaveCount(0);
});

test('a merchant sends a test to their server and sees the answer', async ({ page }) => {
  await signIn(page, 'Mango Stall');
  await forProgrammers(page, 'Notifications');
  await expect(page.getByLabel('Address')).not.toHaveValue('');
  await expect(page.getByText(/^whsec_/)).toHaveCount(0); // not on the screen until someone asks for it
  await page.getByRole('button', { name: 'Show the secret' }).click();
  await expect(page.getByText(/^whsec_/)).toBeVisible();
  await page.getByRole('button', { name: 'Send a test' }).click();
  const test = list(page, 'Notifications').getByRole('listitem').filter({ hasText: 'Webhook test' }).first();
  await expect(test).toContainText('you answered 200', { timeout: 15_000 });
  await page.getByLabel('Address').fill('https://somewhere-else.example/hook');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.locator('.note.bad')).toBeVisible(); // this installation only allows its own receivers
});

test('with a company account nobody handles a key, and a refusal says what to do', async ({ page }) => {
  // The real sign-in, with a second factor, is checked by production-drill. This is about what the console makes of its answers.
  let open = false;
  const keys: (string | undefined)[] = [];
  await page.route('**/v1/session/options', r => r.fulfill({ json: { single_sign_on: 'Pse staff account', staff_keys: false, sandbox: false } }));
  await page.route('**/v1/sandbox/personas', r => r.fulfill({ status: 404, json: {} }));
  await page.route('**/v1/me', r => { keys.push(r.request().headers()['authorization']); return open ? r.fulfill({ json: { name: 'olivia', role: 'operator', merchant_id: null } }) : r.fulfill({ status: 401, json: {} }); });
  const people: { name: string; token: string }[] = await (await page.request.get('/v1/sandbox/personas')).json();
  await page.route('**/v1/admin/**', r => r.continue({ headers: { ...r.request().headers(), authorization: `Bearer ${people.find(p => p.name === 'Olivia')!.token}` } }));
  await page.route('**/v1/session/start?*', r => r.fulfill({ status: 200, contentType: 'text/html', body: 'the company' }));
  await page.goto('/settlement?sign_in=several_roles');
  await expect(page.getByRole('alert')).toContainText('more than one role');
  await expect(page.getByText('Simulated data')).toHaveCount(0);
  await expect(page.getByLabel('Merchants: paste your API key')).toBeVisible();
  await page.getByRole('button', { name: 'Sign in with Pse staff account' }).click();
  await expect(page).toHaveURL(/\/v1\/session\/start\?returnTo=%2Fsettlement$/);
  open = true;
  await page.goto('/settlement');
  await expect(page.locator('.who')).toContainText('oliviaOperator');
  await expect(page.getByRole('heading', { name: 'Prepare a settlement' })).toBeVisible();
  await expect(page.getByLabel('The simulated bank should')).toHaveCount(0);
  expect(keys.every(k => k === undefined), 'no key is sent').toBe(true);
  // Signing out is only believed once the server says so.
  await page.route('**/v1/session/end', r => r.fulfill({ status: 503, contentType: 'application/problem+json', body: '{"code":"temporarily_unavailable","detail":"The database did not answer."}' }));
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'You are still signed in' })).toBeVisible();
  problems.set(page, problems.get(page)!.filter(p => !p.includes('503')));
});

test('a page that nobody touches says so, and an ended session explains itself', async ({ page }) => {
  await signIn(page, 'Olivia');
  const byPerson: boolean[] = [];
  page.on('request', r => { if (r.url().endsWith('/v1/admin/ops/summary')) byPerson.push('pse-person' in r.headers()); });
  await expect.poll(() => byPerson.length, { timeout: 15_000 }).toBeGreaterThan(1);
  expect(byPerson.slice(1), 'news that the page asked for by itself').not.toContain(true);
  const before = byPerson.length;
  await page.mouse.move(200, 200);
  await page.mouse.move(210, 210);
  let told = false;
  page.on('request', r => { told ||= 'pse-person' in r.headers(); });
  await expect.poll(() => told || byPerson.slice(before).includes(true), { timeout: 15_000 }).toBe(true);

  // The same page with a company account, whose session has run out. It is put in place as the next page opens: this one still asks for news, and would be signed out first.
  await page.addInitScript(() => sessionStorage.setItem('pse-session', JSON.stringify({ name: 'olivia', role: 'operator', token: null })));
  await page.route('**/v1/session/options', r => r.fulfill({ json: { single_sign_on: 'Pse staff account', staff_keys: false, sandbox: false } }));
  await page.goto('/reconciliation');
  await expect(page.getByText('You were signed out because nothing happened here for a while')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Sign in with Pse staff account' })).toBeVisible();
  await expect(page).toHaveURL(/\/reconciliation$/);
});

test('a wrong key is refused in plain words', async ({ page }) => {
  await page.goto('/');
  await page.getByText('Sign in with an API key').click();
  await page.getByLabel('Or paste an API key').fill('pse_wrong_000000000000');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Sell, get paid, keep the receipt' })).toBeVisible();
});

test('a pasted key works with the rights of its owner', async ({ page }) => {
  await page.goto('/');
  const people: { name: string; token: string }[] = await page.evaluate(async () => (await fetch('/v1/sandbox/personas')).json());
  await page.getByText('Sign in with an API key').click();
  await page.getByLabel('Or paste an API key').fill(people.find(p => p.name === 'Olivia')!.token);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.locator('.who')).toContainText('OliviaOperator');
  await page.getByRole('link', { name: 'Settlement', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Prepare a settlement' })).toBeVisible();
});

test('the console stops saying that the books balance when it can no longer know', async ({ page }) => {
  await page.clock.install();
  await signIn(page, 'Aim');
  await expect(page.getByText('The books balance')).toBeVisible();
  await page.route('**/v1/admin/ledger/status', r => r.fulfill({ status: 503, contentType: 'application/problem+json', body: '{"code":"temporarily_unavailable","detail":"The database did not answer."}' }));
  await page.clock.runFor(16_000);
  await expect(page.getByRole('alert').filter({ hasText: 'The books cannot be checked' })).toContainText('The database did not answer. They balanced at');
  await expect(page.getByText('The books balance')).toHaveCount(0);
  problems.set(page, problems.get(page)!.filter(p => !p.includes('503'))); // the browser reports the answer made up above
});

test('when the books are broken, nothing on the page says that all is well', async ({ page }) => {
  await page.route('**/v1/admin/ledger/status', async r => {
    const s = await (await r.fetch()).json();
    await r.fulfill({ json: { ...s, debit_minor: s.debit_minor + 500_000, checks: s.checks.map((c: { check: string }) => (c.check === 'journal_balanced' ? { ...c, violations: 1 } : c)) } });
  });
  await signIn(page, 'Aim');
  await expect(page.getByRole('alert').filter({ hasText: 'The books are broken' })).toBeVisible();
  await expect(page.getByText(/^1 of \d+ checks failed at/)).toBeVisible();
  await expect(page.getByText('baht in our bank')).toBeVisible();
  await expect(page.getByText(/All of it belongs to someone|checks passed|The books balance/)).toHaveCount(0);
});

test('answers that take longer than the refresh interval still reach the page', async ({ page }) => {
  await page.route('**/v1/admin/payment-intents?*', async r => { await new Promise(done => setTimeout(done, 3_000)); await r.continue(); });
  await signIn(page, 'Aim');
  await page.getByRole('link', { name: 'Payments', exact: true }).click();
  await expect(list(page, 'Payments').getByRole('listitem').first()).toBeVisible();
});

test('a settlement can stop at an earlier time, and a statement file needs the time it is complete up to', async ({ page }) => {
  await signIn(page, 'Olivia');
  await page.getByRole('link', { name: 'Settlement', exact: true }).click();
  await forShop(page, 'Quiet Bookshop');
  await expect(list(page, 'Payments in this settlement').getByRole('listitem').first()).toBeVisible();
  await page.getByLabel('Payments captured until').fill('2020-01-01T00:00');
  await expect(page.getByText('Choose a later time')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Prepare' })).toBeDisabled();

  await page.getByRole('link', { name: 'Reconciliation' }).click();
  await page.getByLabel('Or a CSV file').setInputFiles({ name: 'provider.csv', mimeType: 'text/csv', buffer: Buffer.from('line_ref,external_id\n') });
  await expect(page.getByRole('button', { name: 'Import statement' })).toBeDisabled();
  await page.getByLabel('Complete up to').fill('2026-01-01T00:00');
  await expect(page.getByRole('button', { name: 'Import statement' })).toBeEnabled();
});

test('day or night is remembered', async ({ page }) => {
  await signIn(page, 'Aim');
  const theme = page.locator('html');
  await expect(theme).toHaveAttribute('data-theme', 'day');
  await page.getByRole('button', { name: 'Switch to night' }).click();
  await expect(theme).toHaveAttribute('data-theme', 'night');
  await page.reload();
  await expect(theme).toHaveAttribute('data-theme', 'night');
  await expect(page.getByRole('button', { name: 'Switch to day' })).toBeVisible();
});

test('the town stands on the side of the books, also when the computer is too busy to keep time', async ({ page }) => {
  // Frames report a time from before the one the page has just read. Amounts once ran backwards here, and every pile was drawn on the wrong side.
  await page.addInitScript(() => {
    const frame = window.requestAnimationFrame.bind(window);
    window.requestAnimationFrame = f => frame(t => f(t - 600));
    const seen: string[] = ((window as unknown as { seen: string[] }).seen = []);
    new MutationObserver(all => all.forEach(m => seen.push((m.target as HTMLElement).dataset.coins ?? ''))).observe(document, { subtree: true, attributeFilter: ['data-coins'] });
  });
  await page.goto('/');
  // 100.00 held; 97.00 and 3.00 owed. One coin is 2.00.
  await expect(page.locator('.town')).toHaveAttribute('data-coins', '50 held, 51 owed');
  const seen: string[] = await page.evaluate(() => (window as unknown as { seen: string[] }).seen);
  expect(seen.map(s => s.match(/\d+/g)!.map(Number)).filter(([held, owed]) => held! > 50 || owed! > 51), 'more coins than there is money').toEqual([]);
});

test('the books can be put back to any journal, and both sides are equal at each of them', async ({ page }) => {
  await signIn(page, 'Aim');
  await page.getByRole('button', { name: 'Replay the books' }).click();
  const replay = page.getByRole('region', { name: 'Replay of the books' });
  const slider = replay.getByRole('slider');
  const signs = () => page.locator('.place').evaluateAll(all => all.reduce((sum, e) => { const minor = Math.round(Number(e.querySelector('span')!.textContent!.replaceAll(',', '').replace('−', '-')) * 100); sum[e.classList.contains('owe') ? 'owed' : 'held'] += Math.abs(minor); return sum; }, { held: 0, owed: 0 }));
  const last = Number(await slider.getAttribute('max'));
  await replay.getByRole('button', { name: 'Pause' }).click();
  for (const at of [1, Math.floor(last / 3), Math.floor(last / 2), last]) {
    await slider.fill(String(at));
    await expect(page.getByText('The accounts are shown as they stood then')).toBeVisible();
    const { held, owed } = await signs();
    expect(held, `journal ${at} of ${last}`).toBe(owed);
    // The page says the same in words and numbers. Only a shop that owes us something has two accounts there and one pile here.
    await expect(page.getByRole('region', { name: 'Accounts' }).getByText(/^after journal \d+$/)).toBeVisible();
    const both = await owedBothWays(page);
    expect(await listed(page), `accounts at journal ${at}`).toEqual({ held: held + both, owed: owed + both });
    expect(held).toBeGreaterThan(0);
  }
  await slider.fill('0');
  await expect(replay.getByText(/^Before the/)).toBeVisible();
  await replay.getByRole('button', { name: 'Back to now' }).click();
  await expect(replay).toHaveCount(0);
  // A sign leads to the account it stands for.
  await page.locator('.place', { hasText: 'Our bank' }).click();
  await expect(page.getByRole('heading', { name: 'Bank clearing' })).toBeVisible();
});

/** What the list of accounts adds up to on each side, in satang. */
async function listed(page: Page) {
  const accounts = page.getByRole('region', { name: 'Accounts' });
  await expect(accounts.locator('.amount').first()).toBeVisible();
  const sum = (side: string) => accounts.locator(`.side.${side} .amount`).evaluateAll(all => all.reduce((n, e) => n + Math.round(Number(e.textContent!.replaceAll(',', '')) * 100), 0));
  return { held: await sum('left'), owed: await sum('right') };
}

/** What merchants owe us and we owe the same merchants, in satang. */
async function owedBothWays(page: Page) {
  const lines = (side: string) => page.getByRole('region', { name: 'Accounts' }).locator(`.side.${side} li`).evaluateAll(all => all.map(e => [e.querySelector('.what')!.textContent!, Math.round(Number(e.querySelector('.amount')?.textContent!.replaceAll(',', '') ?? 0) * 100)] as const));
  const [held, owed] = [await lines('left'), await lines('right')];
  return held.reduce((n, [name, debt]) => n + Math.min(debt, (name.startsWith('Owed by ') && owed.find(([to]) => to === name.replace('Owed by', 'Payable to'))?.[1]) || 0), 0);
}

test('nothing on the page needs the town: without a graphics card the work goes on', async ({ page }) => {
  await page.addInitScript(() => { HTMLCanvasElement.prototype.getContext = () => null; });
  await signIn(page, 'Olivia');
  await expect(page.getByRole('link', { name: 'Bank clearing' }).first()).toBeVisible();
  await page.getByRole('link', { name: 'Payments', exact: true }).click();
  await list(page, 'Payments').getByRole('link').first().click();
  await expect(detail(page).getByRole('list', { name: 'How far the money has come' })).toBeVisible();
  // The past is told by the page too, not only by the town.
  await page.getByRole('link', { name: 'Ledger', exact: true }).click();
  const today = await listed(page);
  expect(today.held).toBeGreaterThan(0);
  await page.getByRole('button', { name: 'Replay the books' }).click();
  await page.getByRole('button', { name: 'Pause' }).click();
  await page.getByRole('region', { name: 'Replay of the books' }).getByRole('slider').fill('0');
  await expect(page.getByRole('region', { name: 'Accounts' }).getByText('before the first journal')).toBeVisible();
  expect(await listed(page)).toEqual({ held: 0, owed: 0 });
  await page.getByRole('button', { name: 'Back to now' }).click();
  await expect.poll(async () => (await listed(page)).held).toBeGreaterThan(0);
  await expect(page.locator('.town canvas')).toHaveCount(0);
});

test('on a phone, opening a payment shows the payment and closing it shows the list', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 780 });
  await signIn(page, 'Olivia');
  await page.getByRole('link', { name: 'Payments', exact: true }).click();
  const all = list(page, 'Payments');
  await all.getByRole('link').last().click();
  await expect(detail(page).getByRole('heading', { level: 2 })).toBeVisible();
  expect(await page.evaluate(() => scrollY), 'starts at the top').toBe(0);
  await expect(all).toBeHidden();
  await page.getByRole('link', { name: 'Close' }).click();
  await expect(all).toBeVisible();
});

test('every page fits a phone', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 780 });
  await signIn(page, 'Olivia');
  for (const name of ['Ledger', 'Payments', 'Settlement', 'Reconciliation', 'Operations']) {
    await page.getByRole('link', { name, exact: true }).click();
    await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
    await page.waitForTimeout(600);
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${name} scrolls sideways`).toBeLessThanOrEqual(0);
    // The town is the top of the page. The heading of the work has to be there without scrolling.
    await expect(page.getByRole('heading', { name, level: 1 })).toBeInViewport();
  }
  // The columns left out of a table are one tap away.
  await page.getByRole('link', { name: 'Audit trail' }).click();
  const audit = page.getByRole('region', { name: 'Audit trail' }).last();
  await expect(audit.getByRole('row').nth(1)).toBeVisible();
  // The longest words that can stand in one row, whatever happened on this copy today.
  await audit.locator('tbody tr').first().evaluate(r => { r.children[1].textContent = 'Bookshop'; r.children[2].textContent = 'Reconciliation'; r.children[4].lastElementChild!.lastChild!.textContent = 'Conflict'; });
  expect(await audit.evaluate(e => e.scrollWidth - e.clientWidth), 'the table is cut off').toBeLessThanOrEqual(0);
  const hidden = audit.getByRole('columnheader', { includeHidden: true });
  const shown = await audit.getByRole('columnheader').count();
  expect(shown).toBeLessThan(await hidden.count());
  await page.getByRole('button', { name: 'Show every column' }).click();
  await expect(audit.getByRole('columnheader')).toHaveCount(await hidden.count());
  // What an approver has to press is on the screen.
  await page.getByRole('button', { name: 'Sign out' }).click();
  await signIn(page, 'Anan');
  await page.getByRole('link', { name: 'Settlement', exact: true }).click();
  await list(page, 'Settlement batches').getByRole('link').first().click();
  await expect(detail(page).getByRole('list', { name: 'How far this settlement has come' })).toBeVisible();
});
