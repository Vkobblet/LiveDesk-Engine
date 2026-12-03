# Working on LiveDesk Engine

Keep desktop acceptance separate from compiler, player preview and CI results. Run the tests documented in TESTING.md before making compatibility claims. Keep fixture media, credentials, personal logs and local libraries out of commits. Never bundle proprietary Wallpaper Engine files. Add license notices for new dependencies. Treat an untested Windows build as prerelease.

Before each continued session, check DEVELOPMENT_STATUS.md, remote changes and active work. Preserve other contributors' commits and avoid duplicate sessions. Update DEVELOPMENT_STATUS.md and EFFECTS_COMPATIBILITY.md with test evidence after meaningful changes. Treat the 10 December 2026 date as a target, never as evidence of completion.

## Branches and releases

- Fetch the canonical Vkobblet/LiveDesk-Engine repository and check open PRs, CI and DEVELOPMENT_STATUS.md before starting work. Start new feature/* and fix/* branches from current develop. Integrate finished work via PRs to develop, preserving both agents' commits; do not force-push or delete another contributor's branches.
- Codex owns renderer and scene work by default. Dot is the single integration and release coordinator. Reserve a new version there before producing an official package. Feature/fix CI artifacts are candidates, not official releases.
- Cut official prereleases only from the tested develop SHA and stable releases only from main. Do not merge a stable promotion until automated checks, Windows 11 Pro 25H2 playback/Explorer acceptance and the reference-scene results are recorded. Keep the 10 December 2026 target; publish only at the tested level.
- Record the package version, full checkout SHA, SHA-256, GitHub Release and private Google Drive backup in the release evidence. Never publish third-party test scenes or personal diagnostics.
