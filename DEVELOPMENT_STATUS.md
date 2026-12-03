# Development status

Updated 2026-12-03. Continue from branch feature/native-scene-renderer, commit d9b758e, after checking the remote and other contributors' changes.

The Rinka/wgpu integration compiles in LiveDesk and provides a separate experimental native preview. Original scene desktop installation remains gated. Asian Temple imports but its full effects, original audio and SceneScript remain unverified and incomplete.

The Windows CI run 47125750755 failed while building Alpha 6. Inspect the failed job logs, correct the build and run the complete checks. Do not equate compilation or preview with Windows desktop acceptance. Run TESTING.md on real Windows, especially 25H2 and monitor/Explorer recovery. Never commit private fixture files.

Next priorities are actual scene rendering, shader resources and multipass effects, particles, scripts and audio, then Windows desktop integration. The editor, localization and requested quality features remain outstanding. Check PR #3 and issue #2 before changing the branch.
