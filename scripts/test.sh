#!/bin/sh
# Inside the dev container: run already-built suites side by side, each with a time limit.
# Usage: scripts/test.sh Unit Integration ...
status=0
for s in "$@"; do ( timeout 240 dotnet test "tests/$s" --no-build --blame-hang-timeout 100s > "/tmp/$s.log" 2>&1; echo $? > "/tmp/$s.code" ) & done
wait
for s in "$@"; do
  code=$(cat "/tmp/$s.code"); [ "$code" = 0 ] || status=1
  echo "== $s (exit $code)"
  grep -vE '^   at |^     at |^  Stack Trace|End of stack|^\[xUnit' "/tmp/$s.log" | grep -vE '^\s*$' | tail -${TAIL:-60}
done
exit $status
