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
mkdir -p docs src/build tests/ios "$ios/buildTransitive"
touch docs/contracts.md src/build/input "$ios/buildTransitive/AdamE.Oahu.iOS.targets" "$ios/buildTransitive/AdamE.Oahu.iOS.props" "$ios/Host.cs"
git add .
git commit -qm baseline
export BASE
BASE=$(git rev-parse HEAD)
git remote add origin "file://$fixture"

# Use a real diff, including a path Git would quote and a rename across the boundary.
touch $'tests/ios/new\nfile'
git add .
git commit -qm platform
[[ $(bash "$here/mac-test-solution.sh" "$BASE") == solution=MacPullRequest.slnx ]]
[[ $(grep -c '\.Tests.csproj' MacPullRequest.slnx) -eq $(($(grep -c '\.Tests.csproj' Oahu.slnx) - 2)) ]]
if grep -Eq 'Build\.Integration\.Tests|Analyzers\.Tests' MacPullRequest.slnx; then exit 1; fi
echo changed > docs/contracts.md
git commit -qam contracts
[[ $(bash "$here/mac-test-solution.sh" HEAD^1) == solution=Oahu.slnx ]]
# Of src/ios, the build integration tests read the targets alone.
echo changed | tee "$ios/buildTransitive/AdamE.Oahu.iOS.props" > "$ios/Host.cs"
git commit -qam ios
[[ $(bash "$here/mac-test-solution.sh" HEAD^1) == solution=MacPullRequest.slnx ]]
echo changed > "$ios/buildTransitive/AdamE.Oahu.iOS.targets"
git commit -qam targets
[[ $(bash "$here/mac-test-solution.sh" HEAD^1) == solution=Oahu.slnx ]]
git mv src/build/input tests/ios/input
git commit -qm moved
[[ $(bash "$here/mac-test-solution.sh" HEAD^1) == solution=Oahu.slnx ]]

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
