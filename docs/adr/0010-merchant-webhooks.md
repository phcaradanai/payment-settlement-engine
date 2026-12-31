# ADR 0010: Notifications to any merchant on the internet

**Status:** accepted

## Problem

Notifications went only to addresses that an operator had put on a list. That is right for a demo and useless for merchants who bring their own servers. But a server that calls any address a customer types in can be turned against its own network: `https://innocent.example` may resolve to `169.254.169.254`, or to a public address when it is checked and a private one when it is called.

## Decision

**Any `https` address with a public name, if `Notifications:AllowPublicHosts` is on.** Port 443, a name and not an address, no user name in it, no reserved ending such as `.internal`. The list still exists for everything else.

**The check happens where the connection is opened.** The worker resolves the name, refuses if any of the addresses is not public, and connects to exactly the addresses it checked. The certificate still has to match the name. Redirects are not followed, proxies and cookies are off, replies are cut off at 64 KB and five seconds. The merchant is told `connection_failed`, as for a name that does not exist. A different answer would let them ask us which names our own network knows. The real reason is in the worker's log.

**Two signatures.** `Pse-Signature` as before, and the `webhook-id`, `webhook-timestamp` and `webhook-signature` headers of [Standard Webhooks](https://www.standardwebhooks.com/), so that merchants can use an existing library.

**A new secret overlaps with the old one.** For a day by default, or for no time after a leak, notifications carry both signatures. Nothing is lost while the merchant changes over.

**Merchants help themselves.** They set the address, send a test, replace the secret and see the last deliveries with what their server answered.

**Patience is a setting.** Each failure doubles the wait, up to six hours. The demo gives up after six tries, about half a minute. In production, 20 tries from five seconds last almost two days. `410 Gone` ends it at once.

**A slow receiver does not hold up the others.** Each round goes from merchant to merchant, takes at most eight notifications of each, and sends up to sixteen at a time. How many are waiting for one merchant makes no difference to the rest: the first version looked only at the 5,000 oldest, and one merchant whose server hangs could fill all of those places. Tests are limited to ten a minute.

## Consequences

- Delivery is at least once and in no fixed order. Merchants have to ignore an `event_id` they have seen, and should read the payment when order matters.
- All secrets are derived from `Notifications:MasterSecret`. No usable secret is in the database, and losing or changing that one value changes the secrets of all merchants at once.
- A public address can still belong to somebody who did not ask for this. The rate per merchant is bounded, and the address belongs to a merchant we know. We do not ask the receiver for consent first.

## Proven by

`ReceiverTests`, among them `A_public_name_that_leads_into_our_network_is_never_connected_to` and `The_receiver_has_to_prove_its_name_with_a_certificate_we_trust`, and `PublicInternetTests` for the address ranges. `A_receiver_that_hangs_does_not_hold_up_the_others` has 6,000 older notifications in front of the one that must get through.
