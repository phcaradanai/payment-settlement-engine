# Security model

This is a lab. It holds no real money, no card data and no personal data, and it has not been audited. Nothing here is a claim of PCI DSS or any other compliance.

## What is protected, and from whom

| Asset | Threat | Control | Test |
|---|---|---|---|
| Ledger | A bug or a stolen application password writes wrong entries | The application role can only call `ledger.post_journal`. Balance, append-only and one-event-once are enforced by PostgreSQL, also against the table owner. | `The_application_role_cannot_bypass_the_posting_function`, `Even_the_table_owner_is_stopped_by_the_constraints` |
| Payouts | One dishonest or careless person | The creator of a batch cannot approve it. The approver must send the amount they saw. The same rule covers manual corrections. | `Creator_cannot_approve_and_the_approver_must_confirm_the_amount`, `A_manual_correction_needs_two_people_and_becomes_a_new_journal` |
| Payouts, ledger | Two people agree on a correction that takes money a payment still needs, or books money twice | A correction is checked against open payments and statements when it is proposed and again when it is approved. See [ADR 0007](../adr/0007-corrections.md). | `A_correction_cannot_take_what_a_payout_under_way_needs`, `An_approval_and_an_import_never_book_the_same_payment_twice` |
| Payouts | A stolen application password adds a payment to an approved batch, or frees a paid one to be paid again | The database accepts the items of a batch once, when they add up to it, and releases them only from a cancelled or failed batch. | `No_payment_can_be_added_to_a_batch_or_leave_it_before_the_batch_has_failed` |
| Merchant data | Another merchant guesses an ID | Every merchant query filters by the key's merchant. A foreign ID answers `404`, as if it did not exist, and the denial is audited. | `Another_merchants_payment_does_not_exist_for_you` |
| API keys | Database leak | Only a SHA-256 of a token with 256 random bits is stored. | `No_secret_is_stored_in_a_usable_form` |
| API keys | A stolen key | Checked on every request, so revoking works at once. Rotation leaves the old key a limited overlap. | `A_revoked_key_stops_working_at_once_and_its_use_is_audited` |
| Payment outcomes | Forged or replayed webhooks | HMAC-SHA256 over the timestamp and raw body, compared in constant time, five-minute window, event ID stored once, two secrets accepted while rotating. | `Webhook_intake_checks_signature_age_and_reuse` |
| Payment outcomes | A *valid* signature with a false outcome | A final outcome is never replaced. The event is kept as a conflict for a person. | `A_signed_event_that_contradicts_the_record_changes_nothing_and_is_kept_for_people` |
| Internal network | A merchant registers an internal address as its notification URL | Destinations must be on an allowlist of host and port, checked on registration and again before every delivery. Redirects are not followed. | `Notification_destinations_must_be_allowlisted` |
| Availability | One merchant floods the API | A token bucket per merchant or staff member, applied after the key is verified. New keys do not bring a new budget. | `One_noisy_merchant_is_slowed_down_and_others_are_not` |
| Availability, API keys | A stranger guesses keys, or uses up a merchant's budget by sending its public key prefix | Before the key is verified only the address counts, with one wider bucket per address. A claimed prefix has no effect on anyone's budget. | `A_stranger_can_neither_use_up_a_merchants_budget_nor_guess_keys_without_limit` |
| Investigations | "Who did this?" | Every change by a person and every refusal is written to an append-only audit trail with actor, reason and request ID. A client that keeps using a revoked or expired key adds one row a minute, not one per request; the metric counts them all. | `Roles_are_enforced_and_denials_audited` |

`Every_endpoint_under_v1_declares_who_may_use_it` fails the build when a new route has no role.

## Roles

| Role | May |
|---|---|
| merchant | Work with its own payments, webhook address and keys |
| operator | Read everything, import statements, close cases, prepare or cancel settlements, propose corrections, manage merchants and keys |
| approver | Read everything, approve or cancel settlements, decide on corrections |
| auditor | Read everything, change nothing |

## Secrets

- `scripts/init-env.sh` writes random values to `.env`, which Git ignores. `.env.example` holds none.
- Logs contain request, payment and attempt IDs. They do not contain tokens, signatures or bodies.
- The sandbox shows its demo sign-ins on the sign-in page. That page exists only when `Sandbox:Enabled` is set, and the API refuses to start with it in the `Production` environment.

## Containers

All services run without root, with a read-only file system, no Linux capabilities and no privilege escalation (PostgreSQL and Kafka keep their images' defaults). Only the API is published, on the loopback address.

## Known gaps

- **Behind a proxy, every client has the proxy's address.** The limit per address would then be shared by all of them. A deployment has to configure trusted forwarded headers first, or enforce that limit in the proxy.
- **No TLS inside the lab.** Traffic stays on one Docker network and on loopback. A deployment needs TLS in front of the API and to the database, the broker and the provider.
- **API keys for people.** The console signs in with a key held in the browser tab's session storage. Real operators need single sign-on with a second factor.
- **One key per webhook direction and environment**, derived or configured, in environment variables. A deployment needs a secret manager.
- **The audit trail is in the same database.** An attacker with owner rights could remove its triggers. A real system ships it elsewhere.
- **Alerts have no receiver.** They are shown in Grafana and sent to nobody.
