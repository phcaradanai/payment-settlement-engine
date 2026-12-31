# Fixtures

Everything here is synthetic. No line describes a real person, merchant, card or payment.

| File | What it is |
|---|---|
| `statement.csv` | A provider statement as the simulator writes it, with errors planted by `make reconcile-demo` |
| `expected-cases.json` | The answer key, written **before** the statement was imported |
| `expected-report.md` | What the reconciler found, graded against the answer key |

The references belong to the sandbox that produced them, so importing this file into another sandbox reports every line as unknown. To see the whole thing work on your own data, run `make reconcile-demo`; it writes the same three files to `out/reconciliation/`.

Statement columns: `line_ref` is unique per statement line, `external_id` is the reference we sent to the provider, amounts are in satang, and `net = gross - fee`. The file starts with a header line. The importer also needs `coverage_through` and a SHA-256 checksum, which travel in the API request and not in the file.
