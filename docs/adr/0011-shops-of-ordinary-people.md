# ADR 0011: A till for ordinary people

**Status:** accepted

## Problem

The engine was correct and of no use to anybody. A merchant was a name with an API key, a payment was a reference with an amount, and the console explained double-entry bookkeeping to people who wanted to sell mangoes. Nothing in it worked without the simulated provider, so nothing in it could be used for real.

What small shops in Thailand take is cash and PromptPay, a bank transfer by QR code that costs them nothing. Both work without a payment company. That is the part that can be real today.

Before building, we looked at what comparable tills offer: [Loyverse](https://loyverse.com/), [Square](https://squareup.com/), [Wongnai POS](https://www.wongnai.com/articles/features-wongnai-pos), the Thai state bank's [Thung Ngern](https://www.ktc.co.th/article/knowledge/everything-you-should-know-shop-money-bag-app) app, and [Open Source POS](https://github.com/opensourcepos/opensourcepos). All of them start from pictures of products. Taken over: amounts to press for cash, baskets that wait, a count of the cash drawer, receipts to send as a picture, and a list of first steps that leaves when it is done. Left out: stock, delivery orders, loyalty cards, receipt printers of their own.

## Decisions

**A sale is not a payment.** `pay.sale` holds what was sold, to the piece, with the name, price and picture of that moment. A card sale also has a payment, under the same ID, and everything said about payments still holds. Cash and transfers have none, and **never reach the ledger**: that ledger says whose money *we* hold, and this money was never ours. `verify_invariants()` checks sales, refunds and drawers with rules of their own.

**A card that is accepted late is still charged.** A card sale takes two steps at the provider, accepting the card and taking the money. If the first answer comes after the till has stopped waiting, the worker takes the second step. It does so for 15 minutes. Later the customer may have paid in another way, so the sale waits for a person. We learned this from a browser test on a busy computer: the amount stayed reserved on the card, the customer saw a bill without a word, and the shop would have had to notice by itself.

**A transfer counts when a person has seen it.** The program cannot look into a bank account. It says so, keeps the sale open, and never takes a photo of a slip as proof. Photos of slips are kept for 90 days, long enough for a customer who comes back with a question. Banks sell notices of incoming transfers to businesses; that would be an adapter like the one for cards.

**The QR code is made here,** by the published EMVCo rules, with a checksum, and tested against examples from others. In the demo it leads to a number that belongs to nobody, so that no visitor can send real money to anyone.

**The basket is the idempotency key.** Pressing twice, a reload, or an answer that got lost cannot sell the same basket twice. All tabs of a browser share one basket. If a basket was paid for and then changed, because the answer got lost, the till says so, and a person decides whether it is a new sale.

**The price is agreed with the server.** The till sends the total it has shown. If a price has changed since, the sale is refused and the new price appears. Nobody is charged something that was not on the screen.

**A receipt's address is a secret of its own.** 128 random bits, not the ID of the sale. It shows what is on the paper and nothing else.

**Shop accounts have a password, and little else.** People at a stall have no company directory. Passwords have at least ten characters, may not contain the sign-in name or be a simple row such as 1234567890, and are stored with PBKDF2 (600,000 rounds, SHA-256). Wrong passwords count per name and address together, so that guessing stops where it happens and nobody can lock an owner out from elsewhere. A wrong name takes as long as a wrong password. A till often stands open, signed in, so whatever could hand over the shop or its transfers asks for the password again. The session is the same kind of cookie that staff get. A cashier can sell and count, and learns what should have been in the drawer only after counting it.

**One environment for shops.** `Shop` has rules between the demo and `Production`: no sandbox, no simulated provider, strong secrets. Without TLS it answers only on the computer it runs on.

**Installing is a double-click.** One script starts everything in Docker, makes the passwords, backs up before each update and every day, and restores. A backup counts only after every row in it could be read back. Kept are the last 14 days and one day of each of the 8 weeks before. We considered a hosted website. It would be easier for shops, but somebody has to pay for it, run it and answer for other people's data. The same installation can be put on a server with one command, with the choice of letting anybody open a shop there.

**Two languages, checked by the compiler.** The English text is the key. A text without a Thai translation does not compile, so no page can be half translated.

## Consequences

- Shops can use it for real, as long as they look into their banking app.
- The figures of a shop and the books of the engine are different things, on different pages. Card money appears in both, cash only in the first.
- Docker is a lot to ask of a person with a stall. It is the price for having no server. A hosted copy would remove it.
- Without e-mail there is no way to reset a password from outside. Whoever can open the program on its computer can.
- A parked basket lives in one browser. Two tills do not see each other's.
- A receipt is not a tax invoice.

## Proven by

`SaleTests`, `ShopTests`, `PromptPayTests`, `tests/E2E/shop.spec.ts`, and `make shop-drill`, which installs a shop, sells, loses it and gets it back.
