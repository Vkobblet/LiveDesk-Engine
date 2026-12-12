#!/usr/bin/env bash
set -euo pipefail

tag="$GITHUB_REF_NAME"
if [[ "$tag" =~ ^beta-([0-9]+)-alpha-([0-9]+)$ ]]; then
  title="Beta ${BASH_REMATCH[1]} – Alpha ${BASH_REMATCH[2]}"
else
  title="$tag"
fi

# Compare the exact remote tag, not a branch that happens to share its name.
tag_ref="refs/tags/$tag"
remote_refs=$(git ls-remote --exit-code "https://github.com/$GITHUB_REPOSITORY.git" "$tag_ref" "$tag_ref^{}")
tag_object= peeled_commit=
while IFS=$'\t' read -r sha ref; do
  case "$ref" in
    "$tag_ref") tag_object="$sha" ;;
    "$tag_ref^{}") peeled_commit="$sha" ;;
  esac
done <<< "$remote_refs"
if [[ -z "$tag_object" || "${peeled_commit:-$tag_object}" != "$GITHUB_SHA" ]]; then
  echo 'Refusing to publish: remote release tag does not point to this build commit.' >&2
  exit 1
fi

assets=(dist/*_GoogleDrive.zip dist/*_GoogleDrive.zip.sha256 dist/*_Online_Setup.exe dist/DesktopDiagnostic.exe tests-report.txt)
# Create only; never edit a published release or replace its assets.
note_args=(--generate-notes)
if [[ -n "${LIVEDESK_RELEASE_NOTES:-}" ]]; then
  note_args=(--notes-file "$LIVEDESK_RELEASE_NOTES")
fi
gh release create "$tag" "${assets[@]}" --repo "$GITHUB_REPOSITORY" --verify-tag --title "$title" --prerelease "${note_args[@]}"
