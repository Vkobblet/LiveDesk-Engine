#!/usr/bin/env bash
# No network, credentials or releases: the Git and GitHub CLI calls are stubs.
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
cd "$tmp"
mkdir bin
cat >bin/git <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
test "$#" -eq 5
test "$1 $2" = 'ls-remote --exit-code'
test "$3" = "https://github.com/$GITHUB_REPOSITORY.git"
test "$4" = "refs/tags/$GITHUB_REF_NAME"
test "$5" = "$4^{}"
[[ -n "$FAKE_TAG" ]] || exit 2
printf '%s\t%s\n' "$FAKE_TAG" "$4"
if [[ -n "$FAKE_PEELED" ]]; then
  printf '%s\t%s\n' "$FAKE_PEELED" "$5"
fi
STUB
cat >bin/gh <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
# Record any call, including an unexpected mutation, before applying assertions.
printf '%s\n' "$@" >>"$GH_LOG"
test "$1 $2 $3" = "release create $GITHUB_REF_NAME"
grep -Fxq -- '--verify-tag' "$GH_LOG"
! grep -Fxq -- '--clobber' "$GH_LOG"
exit "$GH_EXIT"
STUB
chmod +x bin/git bin/gh

export PATH="$tmp/bin:$PATH" GH_LOG="$tmp/gh.log"
export GITHUB_REPOSITORY=example/project GITHUB_REF_NAME=beta-1-alpha-4
export GITHUB_SHA=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
other=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb
run_case() {
  local label=$1 expected=$2 calls=$3 tag=$4 peeled=$5 cli_exit=$6 result=0
  rm -f -- "$GH_LOG"
  FAKE_TAG="$tag" FAKE_PEELED="$peeled" GH_EXIT="$cli_exit" \
    bash "$root/.github/scripts/publish-preview.sh" >result.log 2>&1 || result=$?
  if [[ "$result" != "$expected" ]]; then cat result.log; echo "FAIL $label"; exit 1; fi
  if [[ "$calls" == yes ]]; then
    test "$(grep -Fxc release "$GH_LOG")" -eq 1
    grep -Fxq -- 'Beta 1 – Alpha 4' "$GH_LOG"
  else
    test ! -e "$GH_LOG"
  fi
  echo "PASS $label"
}
run_case lightweight-tag 0 yes "$GITHUB_SHA" '' 0
run_case annotated-tag 0 yes "$other" "$GITHUB_SHA" 0
run_case mismatched-tag 1 no "$other" '' 0
run_case moved-annotated-tag 1 no "$GITHUB_SHA" "$other" 0
run_case missing-tag 2 no '' '' 0
run_case create-error-does-not-overwrite 1 yes "$GITHUB_SHA" '' 1
