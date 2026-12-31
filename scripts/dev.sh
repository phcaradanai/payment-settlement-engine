#!/bin/sh
# Inside the dev container: build everything once and print only warnings and errors. Fails when the build fails.
code=0
dotnet build PaymentSettlementEngine.slnx -v q -m > /tmp/build.log 2>&1 || code=$?
grep -E "error|warn|Elapsed" /tmp/build.log | sed 's/ \[\/work.*//' | sort -u | head -40
exit $code
