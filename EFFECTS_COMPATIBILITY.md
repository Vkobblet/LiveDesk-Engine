# Effects compatibility

| Effect | Status | Evidence |
|---|---|---|
| Ordered scene layers and GPU preview through Rinka | Requires verification | Integration d9b758e; Windows CI incomplete |
| Translated original shaders and particles | Requires verification | Rinka tests are configured in native/rinka/Build.ps1; actual fixture and GPU output unverified |
| TEXB0004 BC1/LZ4 | Partially supported | Regression test in tests/LibrarySmoke/SceneSmoke.cs; commit 23d1f8e |
| Named intermediate render targets and multi-buffer blur | Unsupported | Rinka 0.1.0 import converter rejects multi-buffer effects |
| Original SceneScript and clock | Unsupported | docs/native-scene-renderer.md |
| Scene audio and thunder synchronization | Unsupported | docs/native-scene-renderer.md |
| Desktop playback and Explorer recovery for native scenes | Requires verification | TESTING.md; no interactive acceptance |
