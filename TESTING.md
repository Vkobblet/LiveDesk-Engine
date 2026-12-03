# Testing / Тестирование

The Linux build verifies compilation, logic and packaging. Behind-icons presentation, DWM latency and hardware acceleration require a real Windows desktop.

1. Run DesktopDiagnostic.exe on Windows 11 Pro x64 25H2 build 26200.7462 and on Windows 10. Close other wallpaper applications via the tray first. Record which Direct3D attachment method visibly changes colors behind clickable icons.
2. Apply the bundled MP4, GIF and HTML examples. In Task Manager restart Windows Explorer and confirm the same wallpaper returns. Check Win+D, Win+M, Alt+Tab, fullscreen and virtual desktops. Run TestFlicker.ps1 for 100 minimize/reveal cycles.
3. Repeat with two displays and mixed DPI. Validate autostart, reboot, upgrade, rollback and uninstall. Record OS build, GPU vendor and driver, and report CPU/RAM/GPU/VRAM under the same test conditions.
4. Test Mei Mei locally and report unsupported original effects. Omit third-party wallpaper files from reports. Verify VSTHEMES with an allowed download and a browser-assisted download.

Приложите экспорт диагностики и журнал из %TEMP% после удаления личных путей. Признак успешной приёмки — анимация за значками на реальном рабочем столе.
