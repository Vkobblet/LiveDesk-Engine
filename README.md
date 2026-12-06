# LiveDesk Engine

Free, open-source animated wallpapers for Windows. The published preview release is **1.5.0 Beta 1**. The project file on this branch declares version `1.5.0-alpha.1`. Windows 11 25H2 desktop acceptance is pending. The app does not require Steam, Wallpaper Engine, Linux or WSL.

- [Русская документация](README_RU.md)
- [Downloads and release notes](https://github.com/Vkobblet/LiveDesk-Engine/releases)
- [Testing on a real Windows desktop](TESTING.md)
- [Compatibility matrix (Russian)](docs/COMPATIBILITY.md)
- [Report an issue](https://github.com/Vkobblet/LiveDesk-Engine/issues)

## Install and test

On Windows 10 version 2004 or later or Windows 11 x64, extract the release ZIP and run Setup.exe. The compact installer needs internet access to install Microsoft's WebView2 Runtime when it is missing. Run Portable.cmd to extract the portable copy. Test MP4, GIF and HTML behind the desktop icons before testing a third-party scene. DesktopDiagnostic.exe uses Direct3D without WebView2.

| Format | Current scope |
|---|---|
| MP4, WebM, MOV | Playback depends on WebView2 and installed codecs |
| AVI | Conversion through Windows media components where supported |
| PNG, JPEG, GIF | Image playback |
| WebP | Experimental static and animated playback. Controlled pause for animated files up to 32 MiB requires ImageDecoder; WPF thumbnails and Windows WebView2 require validation |
| BMP | Experimental static image import and playback; Windows WebView2 and WPF require validation |
| HTML/CSS/JavaScript | Isolated local web wallpaper |
| OBJ | Experimental WebGL 2 preview; geometry, normals, UV coordinates and separate embedded MTL `map_Kd` textures (PNG/JPEG/WebP) for material groups. Triangulation has a per-model work limit; unique MTL textures are limited to 32 MiB, MTL references to 1,024, material groups to 4,096 and total MTL reads to 64 MiB and the generated preview to 7 MiB. Skeletal animation and multi-texture materials are not supported |
| glTF 2.0, GLB | Experimental static triangle preview with transforms, normals, UVs and base-color materials. Node traversal is limited to 100,000 visits and generated previews use the OBJ resource limits; animation, skinning, Draco and sparse accessors are unsupported |
| ZIP/RAR/7Z, project.json, scene.pkg, scene.json | Import and inspection. Original scene playback is experimental and incomplete |
| Built-in scene editor | 50 selectable layer types, including 45 animated visual effects; image/video/text/clock/GLSL layers, adjustable motion, parallax, audio response, glow and layer duplication |

Frame-rate limits of 15, 30, 60, 120, 144, 165 and 240 FPS are available for built-in scenes, the Canvas and WebGL loops of imported scenes, and compatible HTML. Actual presentation depends on the display and system.

Build with .NET 10 SDK and NSIS 3 on Windows using `./build.ps1 -GoogleDrivePackage`. Source is GPL-3.0-only. See [Third-party notices](THIRD_PARTY_NOTICES.md).
