# Security model

This is a lab. It holds no real money and no card data, and it has not been audited. A shop that [installs it for itself](../shop/README.md) keeps its own sales and the names of its people in it. Nothing here is a claim of PCI DSS or any other compliance. [Running it for real](production.md) compares it with common standards and lists what is missing.

## What is protected, and from whom

| Asset | Threat | Control | Test |
|---|---|---|---|
| Ledger | A bug or a stolen application password writes wrong entries | The application role can only call `ledger.post_journal`. Balance, append-only and one-event-once are enforced by PostgreSQL, also against the table owner. | `The_application_role_cannot_bypass_the_posting_function`, `Even_the_table_owner_is_stopped_by_the_constraints` |
| Payouts | One dishonest or careless person | The creator of a batch cannot approve it. The approver must send the amount they saw. The same rule covers manual corrections. | `Creator_cannot_approve_and_the_approver_must_confirm_the_amount`, `A_manual_correction_needs_two_people_and_becomes_a_new_journal` |
| Payouts, ledger | Two people agree on a correction that takes money a payment still needs, or books money twice | A correction is checked against open payments and statements when it is proposed and again when it is approved. See [ADR 0007](../adr/0007-corrections.md). | `A_correction_cannot_take_what_a_payout_under_way_needs`, `An_approval_and_an_import_never_book_the_same_payment_twice` |
| Payouts | A stolen application password adds a payment to an approved batch, or frees a paid one to be paid again | The database accepts the items of a batch once, when they add up to it, and releases them only from a cancelled or failed batch. | `No_payment_can_be_added_to_a_batch_or_leave_it_before_the_batch_has_failed` |
| Payouts | A payout leaves an account that does not hold the money | PostgreSQL compares the bank account, less payouts under way, with the amount before the provider is asked. | `A_payout_waits_until_the_bank_account_holds_enough_for_it` |
| Our money | A merchant sells, is paid, refunds everything and disappears | A refund after the payout needs cover: what we still owe the merchant, plus a limit that is zero until an approver sets one. See [ADR 0008](../adr/0008-refunds-after-payout.md). | `A_refund_that_later_payouts_cannot_cover_is_refused`, `Refunds_at_the_same_moment_cannot_together_exceed_what_covers_them` |
| Staff sessions | A stolen or shared credential | Company sign-in with a second factor that is checked, not assumed. The session is a cookie that scripts cannot read, ends when nobody uses it (an open page alone does not count), asks for the password again after that, and can be ended by others at once. See [ADR 0009](../adr/0009-staff-sign-in.md). | `SignInTests`, `make production-drill` |
| Staff sessions | Another website lets the browser act | `SameSite=Strict`, and changes are accepted only from our own pages. | `Another_site_cannot_use_the_session_of_a_signed_in_browser` |
| Four eyes | One person with two names or two roles | The name is tied to the subject at the identity provider for good. Whoever holds two roles cannot sign in. Two accounts of one person are two people to us, so the company may give only one of them a role. | `A_person_stays_the_same_person_for_the_four_eyes_rule` |
| Shop accounts | Somebody guesses a password | At least ten characters, stored with PBKDF2 (600,000 rounds). After five wrong ones the name waits, longer each time, but only for the address the tries came from, so nobody can lock an owner out. Each address has a limit for all names together. A name that does not exist takes as long and gets the same answers. | `Guessing_a_password_is_stopped_where_it_happens_and_changing_it_ends_other_sessions`, `One_stranger_cannot_keep_everybody_else_from_signing_in` |
| Shop accounts, transfers | Somebody finds the till open and signed in | Another owner, a new password for one, and another PromptPay number need the password of the person who is signed in. | `Whoever_finds_a_till_open_can_neither_take_the_shop_over_nor_its_transfers` |
| Shop accounts | A stranger opens the first shop of an installation on the internet | Opening it needs a code that only the installation shows. Production settings without one are refused. | `On_the_internet_only_the_one_with_the_code_opens_the_first_shop` |
| Takings | A cashier hides money from the drawer | Counting comes first, and only then does the till tell what should have been there. What was put in or taken out stays with its reason, person and time, where the owner sees it. Refunds, prices and takings are the owner's. | `ShopTests`, `shop.spec.ts` |
| Transfers | A customer shows a faked slip | A photo never marks a sale as paid. A person has to say that the money is in the bank account, and is told why. | `SaleTests` |
| Receipts | A stranger reads other people's receipts | The address holds 128 random bits, is not the ID of the sale, and shows only what is on the paper. | `SaleTests` |
| Availability | A shop fills the disk with photos | Each shop has room for a fixed amount, 2 GB on a computer of its own and 100 MB where anybody can open one. Slips go after 90 days. | `Photos_have_a_limit_for_each_shop_and_slips_go_after_three_months` |
| Merchant data | Another merchant guesses an ID | Every merchant query filters by the key's merchant. A foreign ID answers `404`, as if it did not exist, and the denial is audited. | `Another_merchants_payment_does_not_exist_for_you` |
| API keys | Database leak | Only a SHA-256 of a token with 256 random bits is stored. | `No_secret_is_stored_in_a_usable_form` |
| API keys | A stolen key | Checked on every request, so revoking works at once. Rotation leaves the old key a limited overlap. | `A_revoked_key_stops_working_at_once_and_its_use_is_audited` |
| Payment outcomes | Forged or replayed webhooks | HMAC-SHA256 over the timestamp and raw body, compared in constant time, five-minute window, event ID stored once, two secrets accepted while rotating. | `Webhook_intake_checks_signature_age_and_reuse` |
| Payment outcomes | A *valid* signature with a false outcome | A final outcome is never replaced. The event is kept as a conflict for a person. | `A_signed_event_that_contradicts_the_record_changes_nothing_and_is_kept_for_people` |
| Internal network | A merchant registers an internal address as its notification URL, or a public name that leads to one | Only listed hosts, or public names over https if that is switched on. The connection goes to the address that was checked. Redirects are not followed. See [ADR 0010](../adr/0010-merchant-webhooks.md). | `Notification_destinations_must_be_allowlisted`, `A_public_name_that_leads_into_our_network_is_never_connected_to` |
| Everything | A demo setting reaches production | `Production` refuses to start and names every unfit setting, never its value. | `ProductionRulesTests`, `make production-drill` |
| Keys and sessions | Somebody listens on the way | Without TLS a request is refused, not redirected, so a key sent in the clear is noticed. Browsers are told to insist on TLS. The database certificate is checked. | `Requests_without_tls_are_refused_and_not_redirected`, `make production-drill` |
| Availability | One merchant floods the API | A token bucket per merchant or staff member, applied after the key is verified. New keys do not bring a new budget. | `One_noisy_merchant_is_slowed_down_and_others_are_not` |
| Availability, API keys | A stranger guesses keys, or uses up a merchant's budget by sending its public key prefix | Before the key is verified only the address counts, with one wider bucket per address. A claimed prefix has no effect on anyone's budget. | `A_stranger_can_neither_use_up_a_merchants_budget_nor_guess_keys_without_limit` |
| Investigations | "Who did this?" | Every change by a person and every refusal is written to an append-only audit trail with actor, reason and request ID. A client that keeps using a revoked or expired key adds one row a minute, not one per request; the metric counts them all. | `Roles_are_enforced_and_denials_audited` |

`Every_endpoint_under_v1_declares_who_may_use_it` fails the build when a new route has no role.

## Roles

| Role | May |
|---|---|
| merchant | Work with its own payments, webhook address, signing secret and keys |
| cashier | Sell, see the sales of the shop, count the drawer |
| operator | Read everything, import statements, close cases, prepare or cancel settlements, propose corrections, manage merchants and keys |
| approver | Read everything, approve or cancel settlements, decide on corrections, set how much a merchant may owe, lock staff out |
| auditor | Read everything, change nothing |

## Secrets

- `scripts/init-env.sh` writes random values to `.env`, which Git ignores. `.env.example` holds none.
- Outside the demo, secrets come as files from the folder in `PSE_SECRETS_DIR`, where Docker, Kubernetes and vaults put them.
- Logs contain request, payment and attempt IDs. They do not contain tokens, signatures or bodies.
- The sandbox shows its demo sign-ins on the sign-in page. That page exists only when `Sandbox:Enabled` is set, and the API refuses to start with it anywhere but in an environment known for made-up money (`Sandbox`, `Development`, `Testing`, `Rehearsal`).

## Containers

All services run without root, with a read-only file system, no Linux capabilities and no privilege escalation (PostgreSQL and Kafka keep their images' defaults). Only the API is published, on the loopback address.

## Supply chain

Base images, services and GitHub actions are pinned by digest, NuGet versions in one file, npm packages by a lock file. Known vulnerabilities in NuGet packages fail the build. `make scan` lists what is inside each image (SBOM) and fails on a serious vulnerability that has a fix; GitHub repeats it every week together with CodeQL. The scanner sees packages and not what is compiled into them: the Kafka client brings its own copies of zlib and OpenSSL, which only an update of that package renews.

## Known gaps

- **The demo that `make up` starts has none of the production settings:** no TLS, staff with API keys in the browser tab's session storage, secrets in environment variables. It listens on loopback only. Do not expose it.
- **Rate limits are kept per copy of the API.** Several copies allow several times the rate. The proxy or gateway in front has to hold the common limit.
- **Closing an account in the company's directory does not end an open session here** for up to ten hours. An approver can end it at once.
- **One master secret for all merchant notifications.** Whoever has it can sign as us towards every merchant.
- **The audit trail is in the same database.** An attacker with owner rights could remove its triggers. A real system ships it elsewhere.
- **Shop accounts have no second factor, no e-mail and no confirmed phone number.** Whoever knows the password is the owner. A forgotten one is replaced on the computer or server where the shop runs.
- **Guessing passwords from many addresses is slowed down for each address only.** A limit for the name alone would let anybody lock its owner out. Ten characters and 600,000 rounds have to hold.
- **Where anybody can open a shop, each can still write any number of sales.** Only photos and products have a limit.
- **Backups of a shop are not encrypted.** They are readable for whoever can read the folder.
- **Alerts have no receiver.** They are shown in Grafana and sent to nobody.
