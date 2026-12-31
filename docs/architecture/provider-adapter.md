# Connecting a real payment provider

Not done here, and not to be done without the owner's permission and keys of an isolated test account. This page says what an adapter has to keep, so that everything behind it stays true. The simulator is the working example.

## Three things to write

### 1. Calls: `IProviderClient`

| Method | Promise |
|---|---|
| `SubmitAsync(attempt)` | Sends one authorize, capture, void, refund or payout with `attempt.ExternalId` as the provider's idempotency key. Sending it again must not do it again. |
| `LookupAsync(externalId)` | Asks what became of it. |

The answer is one of three, and choosing the right one is the whole job:

| Answer | Only when |
|---|---|
| `Known` | The provider has decided, or says clearly that it has not yet. A decline is a decision. |
| `Unknown` | Everything else: timeout, broken connection, 5xx, a rate limit, a reply that cannot be read. Never turn this into a decline. |
| `NotFound` (lookup) | The provider has no such operation. The worker then sends it again with the same `ExternalId`. |

Questions to put to the provider before writing a line:

1. How long does it remember an idempotency key? The worker may resend days later. If keys are forgotten after 24 hours, a resend after that is a second charge, and the adapter has to answer `Unknown` instead of `NotFound` from then on.
2. Can an operation be found by *our* reference, also when it never got an answer? If not, there is no safe recovery.
3. Can "not found" be answered for something that is still on its way?
4. What does it do when a refund is larger than the money it still holds for us?

### 2. Events: a route beside `/v1/webhooks/mock`

Check the provider's own signature over the raw body, refuse old timestamps, translate the body into `ProviderEvent`, and hand it to `WebhookInbox`. The inbox stores first and acknowledges then, ignores repetitions, and keeps contradictions for a person. An event is only a hint: if the provider's events are not signed, call `LookupAsync` and believe that.

The inbox currently writes the fixed provider name `mock`. A second provider needs that column filled properly, and the attempt has to remember which provider it went to.

### 3. Statements: a translation into our CSV

[ADR 0004](../adr/0004-reconciliation.md) lists the columns. Real ones differ in four ways that matter:

- **Provider fees.** Ours are zero, and any other value opens a case. A real contract needs an expense account and a rule for what fee is expected.
- **Net transfers.** The bank sees one sum per day after fees and refunds. The bank account has to be reconciled as well, against the bank's own statement.
- **Time zones** of the cut-off.
- **Chargebacks**, which are not modelled here at all.

## What the merchant API still lacks for it

A payment has an amount and a reference, and nothing about *how* the customer pays. A real one needs the provider's payment token, and for card payments a redirect for 3-D Secure, with a state for "waiting for the customer". Keep it a token made in the customer's browser by the provider's own page. As soon as a card number touches this system, all of it falls under PCI DSS.

## How to know it works

1. Run the simulator's failure tests against the adapter with a fake server: lost reply, late reply, twice, out of order, 5xx, garbage. [ContractTests](../../tests/Contract/ContractTests.cs) shows the shape.
2. With test-mode keys: one payment, one refund, one payout, then a statement. Then pull the network cable during a capture.
3. In production: one merchant, small limits, reconciliation every day, before anybody else is let in.
