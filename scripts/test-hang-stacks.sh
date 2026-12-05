#!/usr/bin/env bash
# After a failed "dotnet test ... --blame-hang-timeout ... --blame-hang-dump-type full --results-directory <folder>":
# names the tests that ran last (the Sequence files of the blame collector) and prints the managed stacks of every
# thread of each hang dump, so the CI log shows where a hanging test waits. Nothing to show: says so and succeeds.
# Usage: scripts/test-hang-stacks.sh TestResults
set -uo pipefail

results="${1:-TestResults}"
if [ ! -d "$results" ]; then
  echo "no test results in $results"
  exit 0
fi

while IFS= read -r sequence; do
  echo "== the tests in the order they ran: $sequence (the last one is the one that hung or crashed)"
  tail -c 6000 "$sequence"
  echo
done < <(find "$results" -name 'Sequence_*.xml' 2>/dev/null)

dumps=()
while IFS= read -r dump; do
  dumps+=("$dump")
done < <(find "$results" -name '*.dmp' 2>/dev/null)

if [ ${#dumps[@]} -eq 0 ]; then
  echo "no hang dump in $results (the blame collector saw no hang, the dump failed, or the step was stopped by its time limit)"
  exit 0
fi

tools="${RUNNER_TEMP:-${TMPDIR:-/tmp}}/dotnet-dump-tool"
if ! dotnet tool install dotnet-dump --tool-path "$tools" >/dev/null 2>&1 && [ ! -e "$tools/dotnet-dump" ] && [ ! -e "$tools/dotnet-dump.exe" ]; then
  echo "dotnet-dump could not be installed; the dumps are: ${dumps[*]}"
  exit 0
fi

# the threads and their stacks; the awaits that wait (an async method waiting on a semaphore shows only there, not on a stack); the live objects of
# Avalonia's dispatcher types, counted (Avalonia.Headless makes one Dispatcher per test: two live ones mean a test's dispatcher was not shut down and
# the test after it may wait on it)
for dump in "${dumps[@]}"; do
  echo "== stacks of every managed thread in $dump"
  "$tools/dotnet-dump" analyze "$dump" -c "clrthreads" -c "clrstack -all" -c "exit" 2>&1 | head -n 4000
  echo "== awaits that wait in $dump"
  "$tools/dotnet-dump" analyze "$dump" -c "dumpasync" -c "exit" 2>&1 | head -n 1500
  echo "== live objects of Avalonia's dispatcher types in $dump"
  "$tools/dotnet-dump" analyze "$dump" -c "dumpheap -stat -live -type Avalonia.Threading.Dispatcher" -c "exit" 2>&1 | head -n 200
done
exit 0
