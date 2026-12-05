# Development status

Updated 2026-12-03. Target milestone: **2026-12-10**. Treat this as a preview milestone unless all applicable acceptance gates are met. `develop` is the integration branch; development continues on separate branches from it; a successful build is not sufficient for a stable release.

## Verified baseline

| Area | Evidence | Limit |
| --- | --- | --- |
| Native scene preview | [PR #9](https://github.com/Vkobblet/LiveDesk-Engine/pull/9) connects the scene to the render target and advances time. The authored readback test verifies a changing frame. | A preview window is not wallpaper placement. Full reference-effect parity is not established. |
| Web wallpaper import | [PR #11](https://github.com/Vkobblet/LiveDesk-Engine/pull/11) includes matching local WebAssembly data sidecars and maintains archive and executable checks. | Import is not browser playback acceptance. |
| Desktop trial | [PR #12](https://github.com/Vkobblet/LiveDesk-Engine/pull/12) adds an opt-in trial on the primary display without changing saved assignments. [Windows CI](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47157502796) builds and tests the trial. | Physical desktop visibility, animation and restoration still need acceptance. |
| Named intermediate targets | [PR #13](https://github.com/Vkobblet/LiveDesk-Engine/pull/13) verifies a single 1:1 RGBA8 scratch target with authored Vulkan pixel readback. | Downsampled buffers, commands, feedback and arbitrary pass graphs are not supported. |
| Startup diagnostics | [PR #14](https://github.com/Vkobblet/LiveDesk-Engine/pull/14), [Windows CI](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47162397873). Apply reports readiness, failure or its last stage on timeout. | A ready renderer and a valid HWND do not prove that the wallpaper is visible. |

## Integration and handoff

- Codex source: [PR #1](https://github.com/Vkobblet/LiveDesk-Engine/pull/1), [PR #3](https://github.com/Vkobblet/LiveDesk-Engine/pull/3), and its [handoff commit](https://github.com/Vkobblet/LiveDesk-Engine/commit/909fd95). The stale Alpha 6 packaging failure in that handoff was addressed by PR #4.
- Dot source: PRs #4 and #6–#15 were stacked on the earlier Codex renderer tip. [PR #15](https://github.com/Vkobblet/LiveDesk-Engine/pull/15) requires a valid Explorer WorkerW and retries discovery after bounded initialization. Desktop visibility still needs interactive verification. The standalone DesktopDiagnostic now compiles the shared layer policy as well; the missing compile item blocked the Alpha 12 package.
- Effects inventory: [PR #5](https://github.com/Vkobblet/LiveDesk-Engine/pull/5), combined with Codex evidence. Repository branches with no unique commits were left unchanged.
- Codex continues renderer and scene work; Dot owns integration, release publishing, and cross-component acceptance. Uncommitted hosted work is not assumed to be in this snapshot: snapshot and inspect it privately before opening further PRs.

## Next work

1. Revalidate the Explorer wallpaper layer after initialization. Verify desktop playback of ordinary video and a native animated scene, then Win+D, Alt+Tab, fullscreen exit, restore, and multiple monitors. Keep [reference-scene acceptance](https://github.com/Vkobblet/LiveDesk-Engine/issues/2) separate from compile and importer checks.
2. Keep the [effects compatibility inventory](https://github.com/Vkobblet/LiveDesk-Engine/pull/5) tied to authored tests and actual reference-scene observations. Named scaled targets, event-driven particles, SceneScript and scene audio are not declared complete.
3. Review active branches and open changes before taking new work. Existing scene and renderer work remains tracked in [PR #1](https://github.com/Vkobblet/LiveDesk-Engine/pull/1) and [PR #3](https://github.com/Vkobblet/LiveDesk-Engine/pull/3); the numbers above link proposed changes, not merged stable features.
4. For the next release candidate, validate a Windows x64 setup, portable package, checksum, documentation, and rollback. Publish only at the tested level and do not bundle third-party wallpapers without permission.

## Integration 2026-12-03

Codex integrates the stacked native renderer and desktop branches into develop through a review PR. The comparison includes PRs #1, #3, #4 and #6–#15 and the separate effect registry PR #5. Original branch tips remain unchanged. The last visible 25H2 desktop acceptance and Asian Temple full-scene playback remain outstanding. CI and integration work must not be interpreted as physical desktop validation.

The #16 Windows 25H2 candidate has a pinned artifact and a private manual record
entry point in TESTING.md. Synthetic verification exercises the recording path.
Interactive diagnostics, bundled playback and reference-scene acceptance are pending.
