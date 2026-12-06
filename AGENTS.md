# Working on LiveDesk Engine

Keep desktop acceptance separate from compiler, player preview and CI results. Run the tests documented in TESTING.md before making compatibility claims. Keep fixture media, credentials, personal logs and local libraries out of commits. Never bundle proprietary Wallpaper Engine files. Add license notices for new dependencies. Treat an untested Windows build as prerelease.

At session start read DEVELOPMENT_STATE.json, PROGRESS.md and NEXT_STEPS.md when present, inspect Git and preserve existing changes. Record verified results and the next action at checkpoints. Scheduled writers must hold an exclusive flock on /tmp/livedesk-development.lock in the shared environment before editing, and stop if the shared checkout or lock cannot be verified.
