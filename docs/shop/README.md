# Open a shop on your own computer

[ภาษาไทย](README.th.md)

This installs the till for one shop: cash, PromptPay transfers to the shop's own account, receipts, takings and a cash drawer. No programming. The first time takes about half an hour, most of it waiting for downloads.

![The selling page of a fruit stall: products with pictures and prices on the left, the basket with the buttons for cash and PromptPay on the right](../images/shop/sell.png)

| Works for real | Does not |
|---|---|
| Cash, with the change to give back | Cards ([what they need](#cards)) |
| A PromptPay QR code with the amount in it. The money goes straight to the bank account of the shop. | Notice that a transfer has arrived. A person looks into the banking app. |
| Receipts to print, or to send as a picture | Tax invoices |
| Takings by day, best sellers, a file for Excel | Stock |
| Cashiers who do not see the takings, and a count of the cash drawer | |

It costs nothing, the data stays on the computer, and once installed it sells without the internet too.

## Install

You need Windows 10 or 11 or a Mac, 8 GB of memory, about 10 GB of free space, and the internet for the first time.

1. Install [Docker Desktop](https://docs.docker.com/get-started/get-docker/), start it once and accept its terms. Wait until it says "Engine running". Under its Settings, "Start Docker Desktop when you sign in to your computer" lets the shop open by itself.
2. Download the [ZIP file](https://github.com/phcaradanai/payment-settlement-engine/archive/refs/heads/main.zip) and unpack it into a folder that stays.
3. Double-click `open-shop.cmd`. On a Mac, right-click `open-shop.command` and choose Open. On Linux, run `sh open-shop.command`. After 5 to 15 minutes the shop opens in the browser at `http://localhost:8090`.
4. Answer three questions: what you sell, what the shop is called, and who you are.

Before the first transfer from a customer, enter the PromptPay number under Settings, Taking money, and scan the code there with your own banking app. **The name that appears has to be yours.** Then send yourself one baht.

## Every day

- **A transfer counts when you have seen it in your banking app.** Pictures of slips can be faked. This program cannot see your bank account.
- Large numbers are typed: press the number in the basket. An emptied basket can be brought back until the next customer begins.
- "Keep for later" parks a basket under a name, which stays when the table orders more. It lives in the browser of that computer only.
- A transfer that has not been seen yet does not hold up the queue. Press "Next customer"; the bill waits on the selling page.
- "Give money back" notes a refund. Cash and transfers are returned by hand. Say whether the money came out of the drawer, or the count will not match.
- A photo of a transfer slip can be kept with the sale, for 90 days.
- Money taken out of the drawer needs a reason. The owner sees who took it, when and what for.
- Under Settings, People, a cashier can sell and count the drawer, but not refund, change prices or see the takings.

## Backups

A backup is written every day, and before each start with `open-shop`, into `shop-files/backups`. The last 14 daily ones are kept, and one for each of the 8 weeks before that. A backup counts only after it could be read back in full. They hold everything about the shop and are **not encrypted**. Copy the newest to another place at least once a week.

`open-shop` shows a menu, and on a command line the same steps are

```sh
sh deploy/shop/shop.sh start | stop | backup | restore FILE | password NAME
```

On Windows it is `powershell -ExecutionPolicy Bypass -File deploy\shop\shop.ps1` with the same words. A restore saves what is there first, and a damaged file changes nothing. If that first step fails, nothing is restored.

- **New computer:** install, put the backup file into `shop-files/backups`, choose "Restore a backup", and sign in as before.
- **New version:** close the shop, unpack the new ZIP into another folder, move `shop-files` over, and open it there.
- **The owner forgot the password:** menu, 4.

The data itself is the Docker volume `pse-shop_data`. Deleting that deletes the shop.

## Phones, other tills, other places

The installation above answers only on the computer it runs on. To reach it from elsewhere it has to run on a server with a domain name that points to it, with ports 80 and 443 open:

```sh
sh deploy/shop/shop.sh online shop.example.com
```

[Caddy](https://caddyserver.com/) gets the certificate and renews it. The command prints a link with a code. Only that link opens the first shop, so that no stranger gets there before you.

### Many shops on one server

With `PSE_SHOP_SIGN_UP=true` in `shop-files/shop.env`, anybody can open a shop there. Each sees only its own data. Whoever runs such a server answers for the data of other people, and has to know what is missing:

- nobody checks an e-mail address or a phone number, and there is no "forgot password" by mail: `shop.sh password NAME` sets a new one
- each shop has room for 100 MB of photos, but nothing limits the number of its sales
- backups are written to the same server, unencrypted, and have to be taken elsewhere
- there is no page to close or delete a shop
- it runs on one machine, without a promise about availability
- privacy law applies, in Thailand the PDPA

## Cards

No card provider is connected. The one in the demo is simulated. To take real cards you need a contract with a payment company or a bank, test keys from them, and a developer who writes the adapter behind [`IProviderClient`](../../src/Payments/ProviderClient.cs). [Running it for real](../architecture/production.md) lists the rest.

## How it is tested

`make shop-drill` goes through all of this in a separate copy: open a shop, sell, back up, restore, refuse a damaged backup, notice one that failed, set a new password, close and open, move to a new computer, and serve it over https. It runs in CI on Linux. On Windows, starting, saving, restoring, refusing a damaged file, a new password and closing were tried with `shop.ps1` on 2027-01-01. The `.command` file has not been tried on a Mac.
