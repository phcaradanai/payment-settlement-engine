# Case study: making a payment ledger that survives its own failures

A personal lab project with simulated money. It describes engineering decisions, not business results.

## The question

A shop asks for 100 baht. The provider takes the money, and the answer gets lost. The shop asks again. What must happen?

Most of this project is that question, asked at every place where a process, a network or a person can fail.

## Four decisions that carried the rest

### 1. "I don't know" is a state

A timeout says nothing about the money. So a timeout never fails a payment and never retries it blindly. The attempt is stored before the call, with a reference the provider will recognise. When the answer is missing, the attempt becomes `UNKNOWN`, the merchant is told `202`, and the worker asks the provider what happened. If the provider has never heard of the reference, that is still not a "no", because the first request may be on its way. The worker sends it again under the same reference.

### 2. One door into the ledger

The application cannot insert a journal entry. It can call one database function, which checks the balance, refuses the same event twice and updates the balances in the same transaction. The rules sit below the code that might be wrong. The tests attack them directly with SQL, also as the owner of the tables.

### 3. Pay merchants from money that arrived

A captured payment is a promise by the provider. It becomes payable when a provider statement confirms it. This one rule connects reconciliation to settlement: a line that does not match blocks the payout by itself, and nobody has to remember to check.

### 4. The checker is not the thing it checks

`verify_invariants()` recomputes balances, fees and payouts from the raw rows and compares them with what the code believed. Every test that touches money ends with it, and the worker runs it every minute. The simulated provider keeps its own database, so "exactly one capture" is counted on the provider's side.

## What went wrong on the way

**Load found what tests could not.** All correctness tests passed, and at 100 requests per second answers took seconds. Every payment updated the same two balance rows and waited in line for them. Spreading those two balances over sixteen rows made the queue much shorter. It also created a new way to be wrong: "never negative" can no longer be checked on one row. The rule had to be proven again for payments and enforced in another way for manual corrections. [ADR 0005](../adr/0005-balance-slots.md) has the reasoning, [benchmarks](../benchmarks/README.md) the numbers.

**Two good guesses did not hold.** Latency at 250 requests per second still varied by a factor of ten between runs. Every flow commits a dozen times, so the disk was the obvious culprit. Turning off the wait for the disk did not make the runs faster, although two pairs of runs are too few to clear it completely. The other programs on the laptop came next, but their recorded CPU use only loosely follows the slow runs. The first series ended there, with the target reported as missed and the cause unknown.

**Counting worked where timing had not.** Timing one run against another on a busy laptop mostly measures the laptop. So the next step was to count what the database does for a single payment flow. It turned out that the driver wiped every connection after every use, and with it the plans PostgreSQL had made for the posting function. Every journal was planned from the beginning. The shared balance rows were also locked first instead of last, so other payments waited while this one wrote its events. Neither looks wrong in the code, and neither gives a wrong result, so no test could complain. [ADR 0006](../adr/0006-keep-plans-and-post-last.md) has the change, and [benchmarks](../benchmarks/README.md#what-made-it-slow) what it saved and what it did not explain.

**The first fix was itself unsafe.** Keeping prepared statements means that a migration can pull a table away from under them. Before release, a test that adds a column to a running system answered `503` until the code learned to drop its connections and run the work again.

**A test asked for too much.** The crash test for notifications expected exactly one delivery. The process died after sending and before writing that down, so a second delivery is correct. The honest promise is "at least once, with a stable ID to recognise repeats", and the test now checks that.

**The manual way in had no walls.** Every automatic path was attacked by tests. Corrections had a second person and looked safe. A separate review of the finished code asked a different question: what does a correction do to a payout that is already on its way? It could take 100 out of 9,700 that the provider then paid in full, and the payout could never be booked. It could also move the money of a disputed payment that a statement moved again later, and the check that should have noticed took corrections at their word. Now a correction may only take what no payment needs, and money that arrives is booked by a statement or by a correction, never by both. [ADR 0007](../adr/0007-corrections.md) has the rules.

**A test suite that failed once in a while.** Two test processes changed the same database role at the same moment. PostgreSQL refused one, and the migrator hid the real error behind "connection is not open". Running four copies at the same moment made it repeatable; then the fix was small.

**"Could somebody run this?" was a different question.** For a long time the answer hid behind the word "lab": keys for staff, no TLS, a nightly dump. Building the missing parts was mostly known work. Trying them on a real identity provider and a killed database was not, because each trial found something that reading had not. Keycloak leaves out *how* a person signed in unless every step is told to say so, so a required second factor would have locked out everybody. Signing out here left the session there open behind a question nobody reads. A synchronous backup stops the database from starting for the first time, because it waits for a copy that cannot exist yet. And the image scanner found a vulnerable library for Windows inside a Linux image. [Running it for real](../architecture/production.md) has the result, and the longer list of what is still missing.

**The new money rules were wrong too, at first.** Refunds after a payout came with tests of their own, and all of them passed. Then the finished code went to two separate reviews, one for the money and one for security. The first found that an ordinary refund could take away what a late one was counting on, that a payout could do the same while the provider had not answered yet, and that a debt could be written off and taken back at the same moment. Each became a test that failed before it was fixed. The second found that one merchant with a hanging server could stop everybody's notifications, and that an open page kept a session alive that nobody was using. The lesson is the one from the corrections, again: tests written with a feature check what its author thought of.

**Correct is not the same as useful.** After all of this it was still a simulator, and nobody without a programmer could have done anything with it: every shop was a name, every payment a number, and nothing worked without the simulated provider. What small shops here take is cash and PromptPay, and neither needs a provider. So the last round built the part that can be real today: a till with pictures, receipts, a cash drawer, Thai, and an installation that starts with a double-click. The rule that kept it honest was to leave that money [out of the ledger](../adr/0011-shops-of-ordinary-people.md), because it was never ours.

**The till sold the same basket to two people.** All tests of the new till had passed when it went to a separate review. That found sixteen things, and the worst were in the part that looked easiest. Two tabs of one browser shared a basket without knowing it. A discount stayed for the next customer. A backup that broke off in the middle was kept as a good one, and a restore could report success without having restored anything. A till is left open and signed in all day, and whoever walked up to it could have changed the number that transfers go to. Each has a test now, or a step in the drill that breaks the thing on purpose.

## What it does not show

No real provider, card or bank, and no shop that uses the till every day yet. Provider fees, disputes, several currencies and tax are left out. The load generator, the database and everything else shared one laptop, so the numbers say how the parts compare, not what a production system would do.

## In one sentence

Implemented an independent simulated payment and settlement engine in C#/.NET 10, PostgreSQL and React, with immutable double-entry ledger, idempotent processing, reconciliation and fault recovery; validated zero unbalanced journals and zero duplicate captures across 43 load runs of up to 250 requests per second, cut the database CPU per payment flow by about half by reusing query plans, batching and shortening locks, and found all 338 expected discrepancies in a 24,134-line statement, using synthetic transactions on one laptop.
