# Testing / Тестирование

The Linux build verifies compilation, logic and packaging. Behind-icons presentation, DWM latency and hardware acceleration require a real Windows desktop.

1. Run DesktopDiagnostic.exe on Windows 11 Pro x64 25H2 build 26200.7462 and on Windows 10. Close other wallpaper applications via the tray first. Record which Direct3D attachment method visibly changes colors behind clickable icons.
2. Apply the bundled MP4, GIF and HTML examples. In Task Manager restart Windows Explorer and confirm the same wallpaper returns. Check Win+D, Win+M, Alt+Tab, fullscreen and virtual desktops. Run TestFlicker.ps1 for 100 minimize/reveal cycles.
3. Repeat with two displays and mixed DPI. Validate autostart, reboot, upgrade, rollback and uninstall. Record OS build, GPU vendor and driver, and report CPU/RAM/GPU/VRAM under the same test conditions.
4. Test Mei Mei locally and report unsupported original effects. Omit third-party wallpaper files from reports. Verify VSTHEMES with an allowed download and a browser-assisted download.

Приложите экспорт диагностики и журнал из %TEMP% после удаления личных путей. Признак успешной приёмки — анимация за значками на реальном рабочем столе.

### Start a Windows 11 Pro 25H2 candidate record

Use Python 3.11+ and the reviewed checkout containing
`docs/windows-25h2-candidate.json`. This pin uses the GitHub Actions artifact
digest for run 47169801207, the version from build.ps1, and the expected PR
merge checkout (parents develop and PR #16 head). Download the **outer**
LiveDeskEngine-preview ZIP from [that run](https://github.com/Vkobblet/LiveDesk-Engine/actions/runs/47169801207).
Keep the output outside the repository.

```sh
python tools/record_25h2.py LiveDeskEngine-preview.zip ../private-25h2.json
```

Use the diagnostic and package from that verified ZIP. The command creates a
fresh record only after verification. Fill in the actual Windows build, GPU,
driver and display settings. Perform the rows in order. For each observed row
replace `not run` with `pass` or `fail` and describe the visible or audible
result. Check icon clicks and continued motion after Win+D and after Explorer
restarts. For the legally held local Asian Temple scene compare each effect to
its reference at the same playback time in preview and on the desktop. Include
timestamps in observations. Leave skipped rows as `not run` and give the reason.
Keep media, screenshots, personal paths and raw diagnostics private.

Windows 11 25H2 and later stable Windows 11 releases are the primary development
and optimization targets for modern Windows and graphics APIs. Retain earlier
Windows 11 and Windows 10. Aim for feature parity and exercise the same playback
matrix on each. Removing Windows 10 support requires owner approval.

The record has four platform groups. Use a fresh run entry for each OS version,
full build and observed API path. Start normally and check that the application
automatically identifies the OS and available capabilities, selects the modern
path when available and falls back when a required API is absent. Record the
actual path and its diagnostic evidence. If the path cannot be observed, mark
that check unverified and describe the missing evidence.

Evaluate each category independently on that configuration:

- **Compatibility** — record API selection and the outcome of each playback row.
- **Stability** — run the 100 minimize/reveal cycles from step 2, count completed
  cycles, and record hangs, crashes and recovery after Explorer restarts.
- **Performance** — record the workload, sample duration, resolution, CPU, RAM,
  GPU, VRAM and frame time. Repeat with the same scene and display settings
  when comparing API paths. Leave unavailable measurements blank.

Keep each category at `not run` (не проверено) until exercised on that build.
A successful CI run supplies no interactive result for any platform.
