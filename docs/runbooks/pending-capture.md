# Pending capture

**Signal:** a payment stays in `CAPTURE_PENDING` (or `AUTH_PENDING`, `VOID_PENDING`, a refund in `PENDING`). Alert "Provider outcome stuck" fires after 15 minutes.

**Meaning:** we asked the provider and do not know the answer. The money may or may not have moved. The API told the client `202` with the current state.

## Check

1. Console, Operations, "Provider calls without an answer": what was asked, when, how often it was looked up and when it is looked up next. `GET /v1/admin/ops/attempts` adds the `external_id` and the last error.
2. Is it one attempt or all of them?
   - **All, growing:** the provider is unreachable or refuses our key. Look at `docker compose --env-file .env -f deploy/compose/compose.yml logs --since 10m worker`.
   - **One:** the provider itself still reports it as pending.
3. Is the worker running? Without it nothing is looked up. Alert "Worker is not reporting" covers this.

## Act

- Restore the connection to the provider, its key, or the worker. Nothing else is needed: the worker looks the attempt up by `external_id`, and resends with the **same** `external_id` if the provider has never heard of it.
- If the client asks: tell them to retry with the same idempotency key, or to read the payment. Both are safe at any time.

## Never

- Do not ask the client to pay again or to use a new idempotency key while the attempt is open.
- Do not mark the payment as failed. Age is not an answer.

## Proven by

`An_unknown_capture_is_reported_as_pending_and_resolved_exactly_once`, `Killing_the_api_during_a_capture_ends_in_exactly_one_capture`, `make fault-demo`.
