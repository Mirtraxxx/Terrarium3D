#!/bin/bash
# The whole suite, from anywhere, in Git Bash:   bash tests/suite.sh [log folder]
# Every check gets its own process, so none can trip over what another left behind (hooks, full
# dust arrays, settings). Six at a time, longest first; the ones that measure time then run alone.
cd "$(dirname "$0")/.." || exit 1
export D="$USERPROFILE/.dotnet/dotnet" O="${1:-$(mktemp -d)}"; mkdir -p "$O"; rm -f "$O"/check-*.log
"$D" build -c Release tests -p:BuildMod=false </dev/null > "$O/build.log" 2>&1 || { grep -m5 " error " "$O/build.log"; exit 1; }
all=$(sed -n '/All =/,/^    };/p' tests/Checks.cs | grep -oE '^ *\("[a-z0-9-]+"' | tr -d ' ("')
timed=$(echo "$all" | grep -xE 'bench-.*|living-cost|frame-rate|first-person|horizon-cache|fast-collision|sand-blast')
long=$(echo match horizon-overlap depth-wide king-slime mesh-faces old-man depth-spread eater-of-worlds mesh-bomb summons liquid | tr ' ' '\n')
one() {
    timeout 300 "$D" run --no-build -c Release --project tests -p:BuildMod=false -- "$1" </dev/null > "$O/check-$1.log" 2>&1
    grep -q "^PASS $1 " "$O/check-$1.log" || { echo "FAIL $1"; grep -A4 "^FAIL" "$O/check-$1.log" | cut -c1-200; }
}
export -f one
{ echo "$all" | grep -xF "$long"; echo "$all" | grep -vxF "$long"; } | grep -vxF "$timed" | xargs -P 6 -I{} bash -c 'one {}'
for t in $timed; do one "$t"; done
passed=$(cat "$O"/check-*.log | grep -cE '^PASS '); total=$(echo "$all" | wc -l)
echo "$passed passed of $total (logs: $O)"; [ "$passed" = "$total" ]
