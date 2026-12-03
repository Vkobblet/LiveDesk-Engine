# Native scene rendering · Alpha 11

The optional Alpha 11 renderer builds Rinka 0.1.0 from pinned GPL-3.0-or-later source. Its Rust/wgpu host provides a GPU render graph, ordered layers, translated shaders, sequential intermediate surfaces and a restricted effect-local named buffer and a parameter-driven particle engine. It uses Vulkan or D3D12 on Windows. The installer built with `-NativeSceneRenderer` includes the patched executable, corresponding upstream source, local patch, build script and license. No third-party wallpaper is shipped.

Import a local scene archive normally. Select **Native scene preview**. The host converts the project in a private temporary directory and runs the native scene in its own window. If Rinka reports a partial conversion, LiveDesk displays the restrictions and asks before opening it. Assets or effects the host cannot translate are not simulated by LiveDesk. A converted project with only static layers is rejected before a preview window opens. The optional assets directory must contain resources you are allowed to use. It is never bundled. In Settings, choose the assets folder or its parent installation folder; use **Clear original assets folder** to fall back to package-only conversion. The application does not look for third-party installations or download their resources. Nothing from this operation is persisted as an eligible desktop assignment.

A failed conversion explicitly says when rendering never started. A partial import reports visible particle layers, mesh animation definitions, and active effects that reference the renderer's time uniform. These counts describe the converted manifest, not observed frame changes: a shader may not use time in its final output, and a particle system may not emit while observed. If no original assets folder is configured, the partial/failure diagnostic also notes that built-in resources may be missing.

Static child particle systems are attached at their configured offset even when the parent sprite texture is missing. Per-particle spawn, follow and death events are still unsupported. See the [official child particles reference](https://docs.wallpaperengine.io/en/scene/particles/component/children.html).

The preview attaches the converted scene to the render target, requests the initial frame explicitly, and advances animated scenes using monotonic elapsed time. The host regression checks the clear color and a delayed particle with offscreen readback; it does not certify Windows window presentation.

### Experimental Windows desktop trial
With a native build, use **Desktop trial (30 sec)** for an imported scene and confirm the warning. The trial uses only the primary display. Existing LiveDesk wallpapers are hidden temporarily on all displays; saved assignments are not modified and the regular renderer is resumed afterward. A Windows job object terminates the trial host if LiveDesk closes unexpectedly. This is separate from **Apply**, which does not yet save native scene assignments.

On a physical Windows machine, start a trial, press Win+D, and verify that the scene appears behind the icons and animates. Switch with Alt+Tab, minimize, and reveal the desktop again. Confirm the previous wallpapers return when the trial ends. Note any flash, nonresponsive icons, or failure to restore. Compilation and protocol tests do not establish these visual results.

| Feature | Alpha 11 status |
|---|---|
| Ordered layers, native blend and textures | Delegated to Rinka. Windows GPU acceptance pending. |
| Original GLSL effects and multipass | Uses Rinka's translator where it supports the shader and uniforms. A single effect-local RGBA8 scratch buffer at original scale can be written and read later in the same effect without replacing the main frame. Authored Vulkan readback tests compare pixels. Multi-buffer, rescaled and feedback effects are still unsupported. |
| SHDV / DXBC | No direct execution in this wgpu backend. Direct3D 11 loading and binding would require a distinct backend. |
| Fog, rain, splashes, leaves, birds and lightning | Rinka can convert supported emitters and operators. The exact scene and each effect still require acceptance. |
| Motion regression | A synthetic native GPU readback test compares frames before and after a delayed particle emission. Runner output must be checked for an unavailable GPU. |
| Clock, original sound and thunder sync | No original SceneScript or sound execution in this integration. |
| Desktop presentation | Existing compatibility gate remains in force. Multi-monitor assignment and Explorer recovery are pending native visual acceptance. |

Verification on a real Windows system: first run the imported scene in a native preview, compare effects to the reference, and record which objects actually animate. Do not treat compilation, a render test with generated media, or the presence of a preview window as proof that the original scene works on the desktop.

Build on Windows with .NET 10 SDK, Rust stable/MSVC, Visual Studio Build Tools and NSIS: `./build.ps1 -GoogleDrivePackage -NativeSceneRenderer`.
