-- Finding a payment by the start of its order reference, whatever the case. "C" order makes a prefix one contiguous range,
-- which stays an index scan in a prepared statement, where LIKE with a parameter would not.
create index intent_reference on pay.payment_intent (lower(reference) collate "C");
