# Broker outage

**Signal:** alert "Events are not leaving". Console, Operations: "Events waiting for the broker" grows.

**Meaning:** Kafka does not accept events. **Payments, refunds, settlement and the ledger are not affected**, because events are written to the outbox in the same transaction as the money and leave afterwards.

## Act

1. Check the broker: `docker compose --env-file .env -f deploy/compose/compose.yml ps kafka` and its logs.
2. Start it: `docker compose --env-file .env -f deploy/compose/compose.yml start kafka`.
3. Watch the backlog fall to zero. It needs no replay and no command.

Merchants may receive a notification twice. They deduplicate by event ID, which is in every notification.

## Notifications that were given up

A separate problem: the event left, but the merchant's endpoint refused it six times. Console, Operations, "Merchant notifications", lists them. Ask the merchant to fix the endpoint, then press "Send again". After a longer outage at the merchant, choose "Show: gave up". The button above the list then queues all of them at once.

## Running without a broker

Set `PSE_BROKERS=` (empty) and restart the worker. Events then go straight from the outbox to the notification sender inside the worker.

## Proven by

`make fault-demo` stops the real broker, takes payments, starts it again and waits for every notification. `An_event_published_right_before_a_crash_is_published_again_and_notified_once`.
