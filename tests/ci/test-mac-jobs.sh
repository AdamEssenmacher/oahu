#!/usr/bin/env bash
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
cp Oahu.slnx "$fixture/"
cd "$fixture"
git init -q
git config user.name Fixture
git config user.email fixture@example.invalid
ios=src/ios/AdamE.Oahu.iOS
macos=src/macos/AdamE.Oahu.macOS
mkdir -p docs src/build src/hosts/apple tests/ios "$ios/buildTransitive" "$macos/buildTransitive"
touch docs/contracts.md src/build/input "$ios/buildTransitive/AdamE.Oahu.iOS.targets" "$ios/buildTransitive/AdamE.Oahu.iOS.props" "$ios/Host.cs"
touch src/hosts/apple/AdamE.Oahu.Apple.targets src/hosts/apple/Host.cs "$macos/buildTransitive/AdamE.Oahu.macOS.targets"
touch "$macos/buildTransitive/AdamE.Oahu.macOS.props" "$macos/buildTransitive/oahu-extract-runtime.sh"
git add .
git commit -qm baseline
export BASE
BASE=$(git rev-parse HEAD)
git remote add origin "file://$fixture"

# It exits by itself: before bash 4.1, which macOS has, set -e does not act on a failed [[.
selects() {
    local actual
    actual=$(bash "$here/mac-test-solution.sh" "$1")
    [[ $actual == "solution=$2" ]] || { echo "Unexpected $actual, not $2, for $(git log -1 --format=%s)" >&2; exit 1; }
}

# Use a real diff, including a path Git would quote and a rename across the boundary.
touch $'tests/ios/new\nfile'
git add .
git commit -qm platform
selects "$BASE" MacPullRequest.slnx
[[ $(grep -c '\.Tests.csproj' MacPullRequest.slnx) -eq $(($(grep -c '\.Tests.csproj' Oahu.slnx) - 2)) ]] ||
    { echo 'MacPullRequest.slnx does not leave out two test projects.' >&2; exit 1; }
if grep -Eq 'Build\.Integration\.Tests|Analyzers\.Tests' MacPullRequest.slnx; then exit 1; fi
mkdir -p tests/macos
touch src/macos/Host.cs tests/macos/run-smoke.sh
git add src/macos tests/macos
git commit -qm macos
selects HEAD^1 MacPullRequest.slnx
echo changed > docs/contracts.md
git commit -qam contracts
selects HEAD^1 Oahu.slnx
# Of the Apple hosts, the build integration tests read the targets alone, and the script that the macOS host's run.
echo changed | tee "$ios/buildTransitive/AdamE.Oahu.iOS.props" "$macos/buildTransitive/AdamE.Oahu.macOS.props" src/hosts/apple/Host.cs > "$ios/Host.cs"
git commit -qam hosts
selects HEAD^1 MacPullRequest.slnx
for targets in "$ios/buildTransitive/AdamE.Oahu.iOS.targets" "$macos/buildTransitive/AdamE.Oahu.macOS.targets" \
    "$macos/buildTransitive/oahu-extract-runtime.sh" src/hosts/apple/AdamE.Oahu.Apple.targets; do
    echo changed > "$targets"
    git commit -qam "$targets"
    selects HEAD^1 Oahu.slnx
done
git mv src/build/input tests/ios/input
git commit -qm moved
selects HEAD^1 Oahu.slnx

cat > gh <<'FAKE'
#!/usr/bin/env bash
case "$*" in
    */workflows/*) echo "2 $BASE"; echo "1 $BASE" ;;
    */runs/2/jobs*) echo '{"jobs":[{"conclusion":"skipped","name":"Simulator"}]}' ;;
    */runs/1/jobs*)
        jq -n --arg result "$RESULT" --argjson steps "$STEPS" '
            {jobs: [{name: "Simulator", conclusion: (if $result == "null" then null else $result end),
                steps: [$steps[] | {name: ., conclusion: "failure"}]}]}' ;;
    *) exit 1 ;;
esac
FAKE
chmod +x gh
export PATH="$fixture:$PATH" GITHUB_RUN_ID=3
check() {
    local actual
    actual=$(RESULT="$1" STEPS="$2" bash "$here/changed-on-main.sh" "${5:-push}" owner/repo Simulator "$3")
    [[ $actual == "run=$4" ]] || { echo "Unexpected decision $actual for $*" >&2; exit 1; }
}
check failure '["UI tests"]' unchanged true
export COMPARE_FAILED_STEP="UI tests"
check failure '["UI tests"]' unchanged false
check failure '["UI tests"]' src/build true
check failure '["Build"]' unchanged true
check failure '["Install the packaged consumer on the simulator"]' unchanged true
check failure '["UI tests","Cleanup"]' unchanged true
check failure '[]' unchanged true
check cancelled '[]' unchanged true
check null '[]' unchanged false
check success '[]' unchanged true workflow_dispatch
check success '[]' unchanged false
check success '[]' tests/ios true
echo 'Mac job selection passed.'
