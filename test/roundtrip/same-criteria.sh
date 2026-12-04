#!/usr/bin/env bash
# The thirteen criteria of chain C with and without the measurement checks:
# runs `uaaml roundtrip --inverse` over a list of NodeSets twice, once plain and
# once with --extended --twice --load-check, and compares the two reports
# without their duration lines. They must be the same (docs/roundtrip.md,
# "Measurement checks").
#
# usage: same-criteria.sh <uaaml> <folder the list's paths are relative to> <list> <output folder> [extra --search folders...]
#   <list>: one NodeSet path per line (a files.txt with "path  sha256:..." works too).
#   Every folder of the list is searched, as in the runs of record, plus the extra folders.
set -e
UAAML=$(cd "$(dirname "$1")" && pwd)/$(basename "$1"); BASE=$2; LIST=$(cd "$(dirname "$3")" && pwd)/$(basename "$3"); OUT=$4; shift 4
mkdir -p "$OUT"; OUT=$(cd "$OUT" && pwd)
ARGS=(); while read -r f _; do [ -n "$f" ] && ARGS+=("$f"); done < "$LIST"
cd "$BASE"
SEARCH=()
for d in $(printf '%s\n' "${ARGS[@]}" | xargs -n1 dirname | sort -u); do SEARCH+=(--search "$d"); done
for d in "$@"; do SEARCH+=(--search "$d"); done
"$UAAML" roundtrip "${ARGS[@]}" "${SEARCH[@]}" --inverse -o "$OUT/plain.md" > "$OUT/plain.log" 2>&1 &
"$UAAML" roundtrip "${ARGS[@]}" "${SEARCH[@]}" --inverse --extended --twice --load-check -o "$OUT/checked.md" > "$OUT/checked.log" 2>&1 &
wait
if diff <(grep -v '^Duration: ' "$OUT/plain.md") <(grep -v '^Duration: ' "$OUT/checked.md") > "$OUT/criteria.diff"; then
  echo "same: the thirteen criteria of ${#ARGS[@]} NodeSets are identical with and without the checks" | tee "$OUT/result.txt"
else
  echo "DIFFERENT: see $OUT/criteria.diff" | tee "$OUT/result.txt"; exit 1
fi
