#!/bin/sh
# Verify the packed Sy11a.Analyzers nupkg matches the policy closure,
# and the packed Sy11a.Lint nupkg ships exactly one
# tools/net11.0/any/YamlDotNet.dll whose SHA-256 matches
# lint-yamldotnet.sha256 next to the closure file. Closure drift fails
# profile runs closed with SY-TRUST; the YamlDotNet pin is checked
# only here, at release time.

set -eu

if [ $# -ne 2 ]; then
    echo "check-policy-closure: usage: check-policy-closure.sh <out-dir> <closure-file>" >&2
    exit 2
fi

out_dir=$1
closure_file=$2

if [ ! -d "$out_dir" ]; then
    echo "check-policy-closure: out directory '$out_dir' does not exist" >&2
    exit 1
fi

if [ ! -f "$closure_file" ]; then
    echo "check-policy-closure: closure file '$closure_file' does not exist" >&2
    exit 1
fi

# Exactly one Sy11a.Analyzers nupkg and one Sy11a.Lint nupkg, otherwise the
# unpack target is ambiguous and the comparison is meaningless.
analyzers_count=$(find "$out_dir" -maxdepth 1 -name 'Sy11a.Analyzers.*.nupkg' | wc -l)
lint_count=$(find "$out_dir" -maxdepth 1 -name 'Sy11a.Lint.*.nupkg' | wc -l)
if [ "$analyzers_count" -ne 1 ]; then
    echo "check-policy-closure: expected exactly one 'Sy11a.Analyzers.*.nupkg' in '$out_dir', found $analyzers_count" >&2
    exit 1
fi
if [ "$lint_count" -ne 1 ]; then
    echo "check-policy-closure: expected exactly one 'Sy11a.Lint.*.nupkg' in '$out_dir', found $lint_count" >&2
    exit 1
fi

analyzers_nupkg=$(find "$out_dir" -maxdepth 1 -name 'Sy11a.Analyzers.*.nupkg' | head -n 1)
lint_nupkg=$(find "$out_dir" -maxdepth 1 -name 'Sy11a.Lint.*.nupkg' | head -n 1)

# Unzip the analyzers nupkg into a temp dir. The EXIT trap removes it on
# every exit path (success, error, signal). The INT/TERM/HUP trap exits
# 130 so a Ctrl-C terminates the script instead of continuing with a
# misleading later failure (and re-running the cleanup). The closure
# carries one line per entry under analyzers/, build/, and
# buildTransitive/ in the form "<tag> <id> <relative-path> <sha256>"
# (lowercase hex); the packed files must hash to the same values,
# otherwise every profile run fails closed with SY-TRUST.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
trap 'exit 130' INT TERM HUP

unzip -q "$analyzers_nupkg" -d "$work"

# Hash every file under analyzers/, build/, and buildTransitive/ in the
# unpacked nupkg. The find runs inside the work subshell (cd) so the
# relative paths are package-relative (no $work prefix) and the search
# stays inside the unpacked layout (a TMPDIR containing 'analyzers',
# 'build', or 'buildTransitive' cannot bleed in). `-exec sha256sum {} +`
# never splits paths, so names with spaces or glob characters are hashed
# correctly. Paths with spaces would still not match the closure:
# NuGet stores them %-escaped in the zip, but this package's flat
# build/ and buildTransitive folders never have them.
packed=$work/packed.sorted.txt
( cd "$work" && find analyzers buildTransitive build -type f -exec sha256sum {} + ) \
    | awk '{ print $2 " " $1 }' | sort > "$packed"
test -s "$packed"

# The closure file format: "package <id> <version>" lines and
# "<tag> <id> <relative-path> <sha256>" lines. We take only the
# "dll"/"file"/"msbuild" lines for sy11a.analyzers (the third-party
# package lines are not packed in this nupkg; they live in their own
# feeds). "file" covers buildTransitive; "msbuild" covers build (NuGet
# imports both into every consumer build, so a swap of either set would
# persist and every profile run must catch it).
closure=$work/closure.txt
awk '
    ($1 == "dll" || $1 == "file" || $1 == "msbuild") && $2 == "sy11a.analyzers" {
        hash = tolower($4)
        print $3 " " hash
    }
' "$closure_file" | sort > "$closure"

if ! diff -u "$packed" "$closure" > "$work/diff.txt"; then
    cat "$work/diff.txt"
    echo "check-policy-closure: the packed Sy11a.Analyzers does not match the closure file at '$closure_file'" >&2
    exit 1
fi

# Step 7 (R-080): the lint tool loads YamlDotNet itself for
# <ws>/verdicts.yaml, so Sy11a.Lint ships its own YamlDotNet copy under
# tools/net11.0/any/ (the net10.0 build - YamlDotNet 18.1.0 ships no
# net11.0 lib folder; the closure carries only the netstandard2.0 copy -
# a DIFFERENT file). The copy's hash is pinned in lint-yamldotnet.sha256;
# the pin makes sure the released tool ships the YamlDotNet bytes the
# build was made against.
lint_yaml_sha256_file=$(dirname "$closure_file")/lint-yamldotnet.sha256
if [ ! -f "$lint_yaml_sha256_file" ]; then
    echo "check-policy-closure: expected a non-empty lint-yamldotnet.sha256 file at '$lint_yaml_sha256_file'" >&2
    exit 1
fi
lint_yaml_sha256=$(tr -d '[:space:]' < "$lint_yaml_sha256_file")
if [ -z "$lint_yaml_sha256" ]; then
    echo "check-policy-closure: expected a non-empty lint-yamldotnet.sha256 file at '$lint_yaml_sha256_file'" >&2
    exit 1
fi

entries=$work/lint-entries.txt
unzip -Z1 "$lint_nupkg" > "$entries"
if grep -i -E '^tools/.*Sy11a\.Analyzers[^/]*\.dll$' "$entries"; then
    echo "check-policy-closure: lint nupkg must not contain the entries above (analyzers DLLs under tools/)" >&2
    exit 1
fi

# Exactly one YamlDotNet.dll is allowed under tools/: the copy
# the lint tool loads at runtime (the net10.0 build under
# tools/net11.0/any/). Any other entry whose file name is
# YamlDotNet.dll fails by name (a transitive dep that surfaced under
# tools/<other-tfm>/any/, or the closure-pinned netstandard2.0 copy
# slipping in through a transitive restore), and a missing entry
# fails because the tool cannot read verdicts.yaml without it. The
# grep is wrapped in `|| true` because grep returns 1 when there is
# no match, and errexit would otherwise exit the script before the
# missing-entry branch below can report the failure.
yaml_expected='tools/net11.0/any/YamlDotNet.dll'
yaml_entries=$work/yaml-nupkg-entries.txt
grep -i -E '^tools/(.*/)?YamlDotNet\.dll$' "$entries" > "$yaml_entries" || true
yaml_count=$(wc -l < "$yaml_entries" | tr -d ' ')
if [ "$yaml_count" -eq 0 ]; then
    echo "check-policy-closure: lint nupkg must contain exactly one YamlDotNet.dll under tools/ (the copy the lint tool loads to read verdicts.yaml); found none" >&2
    exit 1
fi
if [ "$yaml_count" -ne 1 ] || [ "$(cat "$yaml_entries")" != "$yaml_expected" ]; then
    echo "check-policy-closure: only one YamlDotNet.dll is allowed under tools/ ('$yaml_expected'); found $yaml_count: $(tr '\n' ' ' < "$yaml_entries")" >&2
    exit 1
fi

# The single allowed entry's SHA-256 must equal the hash the lint
# build recorded at lint-yamldotnet.sha256. Mismatches fail by name
# with both hashes so the maintainer sees which side drifted (a
# package rebuild, an unsigned-binary drop-in, etc.).
extracted=$work/yaml-extracted.dll
unzip -p "$lint_nupkg" "$yaml_expected" > "$extracted"
yaml_actual_hash=$(sha256sum "$extracted" | awk '{ print $1 }')
if [ "$yaml_actual_hash" != "$lint_yaml_sha256" ]; then
    echo "check-policy-closure: $yaml_expected SHA-256 mismatch: package=$yaml_actual_hash lint-yamldotnet.sha256=$lint_yaml_sha256" >&2
    exit 1
fi

count=$(wc -l < "$packed" | tr -d ' ')
echo "check-policy-closure: $count files match"
