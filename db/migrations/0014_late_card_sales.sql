-- The worker looks every second for card sales whose card was accepted late. Only the till writes such keys, so the index stays
-- empty for payments that come through the API.
create index attempt_of_sale on pay.attempt (created_at) where operation = 'AUTHORIZE' and idem_key like 'sale-%';
