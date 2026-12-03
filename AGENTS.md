# Working on LiveDesk Engine

Keep desktop acceptance separate from compiler, player preview and CI results. Run the tests documented in TESTING.md before making compatibility claims. Keep fixture media, credentials, personal logs and local libraries out of commits. Never bundle proprietary Wallpaper Engine files. Add license notices for new dependencies. Treat an untested Windows build as prerelease.

Before each continued session, check DEVELOPMENT_STATUS.md, remote changes and active work. Preserve other contributors' commits and avoid duplicate sessions. Update DEVELOPMENT_STATUS.md and EFFECTS_COMPATIBILITY.md with test evidence after meaningful changes. Treat the 10 December 2026 date as a target, never as evidence of completion.

## Branch coordination

Codex coordinates integration and official builds. Start new work from the latest develop; deliver reviewed changes through pull requests to develop. Dot works on unoccupied components. Preserve all active branches and never force-push. Stable releases use main. Preview releases use verified develop and carry a unique version and commit SHA. Before a task check remote branches, pull requests and active sessions.
