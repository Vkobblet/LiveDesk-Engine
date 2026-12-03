# Integration architecture

Codex coordinates integration and official builds. Dot and other contributors work on non-overlapping tasks from the current develop branch and submit reviewed pull requests to develop. main is the stable release line. Never force-push or remove active work. Official preview builds originate from verified develop commits and include a unique version and commit SHA.

The current candidate merges the renderer and desktop branch stack through PR #15 with the separate effects registry. Native scene support uses the Rinka/wgpu host and a confined import path. Standard image, video and HTML output uses WebView2 and the existing desktop integration. The native desktop trial is experimental. See EFFECTS_COMPATIBILITY.md and DEVELOPMENT_STATUS.md for evidence and pending acceptance.

Testing the Windows desktop, Explorer recovery and Asian Temple on Windows 11 25H2 remains an explicit release gate. Automated builds and GPU readback do not replace desktop acceptance. SceneScript, scene audio and complete effect compatibility remain incomplete.
