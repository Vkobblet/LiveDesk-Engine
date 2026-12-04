# LiveDesk Engine

Free, open-source animated wallpapers for Windows. The current preview release is **1.5.0 Beta 1**. Windows 11 25H2 desktop acceptance is pending. The app does not require Steam, Wallpaper Engine, Linux or WSL.

- [Русская документация](README_RU.md)
- [Downloads and release notes](https://github.com/kvn240911-source/LiveDesk-Engine/releases)
- [Testing on a real Windows desktop](TESTING.md)
- [Report an issue](https://github.com/kvn240911-source/LiveDesk-Engine/issues)

## Install and test

On Windows 10 version 2004 or later or Windows 11 x64, extract the release ZIP and run Setup.exe. The compact installer needs internet access to install Microsoft's WebView2 Runtime when it is missing. Run Portable.cmd to extract the portable copy. Test MP4, GIF and HTML behind the desktop icons before testing a third-party scene. DesktopDiagnostic.exe uses Direct3D without WebView2.

| Format | Current scope |
|---|---|
| MP4, WebM, MOV | Playback depends on WebView2 and installed codecs |
| AVI | Conversion through Windows media components where supported |
| PNG, JPEG, BMP, WebP, AVIF, SVG, GIF | Static and animated image playback through WebView2; actual decoding depends on the installed WebView2 runtime |
| HTML/CSS/JavaScript | Isolated local web wallpaper |
| OBJ | Experimental WebGL 2 preview; geometry, normals, UV coordinates and one embedded MTL `map_Kd` texture (PNG/JPEG/WebP) per model. Skeletal animation and multi-texture materials are not supported |
| ZIP/RAR/7Z, project.json, scene.pkg, scene.json | Import and inspection. Original scene playback is experimental and incomplete |
| Built-in scene editor | 50 selectable layer types, including 45 animated visual effects; image/video/text/clock/GLSL layers, adjustable motion, parallax, audio response, glow and layer duplication |

Build with .NET 10 SDK and NSIS 3 on Windows using `./build.ps1 -GoogleDrivePackage`. Source is GPL-3.0-only. See [Third-party notices](THIRD_PARTY_NOTICES.md).
