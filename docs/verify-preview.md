# Verify a LiveDesk preview before distribution

For the version/SHA-aware build introduced in integration PR #16, use the ZIP
downloaded from the successful **push** workflow on `develop`. From the Actions
artifact metadata, copy the artifact SHA-256. Use the full commit SHA checked
out by the workflow, not the latest branch SHA if it has moved.

```sh
python tools/verify_preview.py artifact.zip <artifact-sha256> <full-commit-sha> <version>
python -m unittest discover -s tools
```

The verifier requires Python 3.11 or newer and performs read-only checks. It confirms both ZIP digests, the
release archive's source manifest, the installer version and commit, and the
library and browser bridge test reports. It neither runs the installer nor extracts files
into the working tree. A successful result is not interactive Windows desktop
acceptance, a code signature or proof of scene compatibility. Do not copy
private media or machine logs into the repository.
