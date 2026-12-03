param(
    [ValidateRange(1, 1000)][int]$Cycles = 100,
    [ValidateRange(30, 2000)][int]$ThresholdMs = 100
)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class LiveDeskPixel {
    [DllImport("user32.dll")] private static extern System.IntPtr GetDC(System.IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(System.IntPtr hwnd, System.IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(System.IntPtr dc, int x, int y);
    public static uint Read(int x, int y) {
        var dc = GetDC(System.IntPtr.Zero);
        if (dc == System.IntPtr.Zero) return uint.MaxValue;
        try { return GetPixel(dc, x, y); }
        finally { ReleaseDC(System.IntPtr.Zero, dc); }
    }
}
'@
function Test-Color([uint32]$pixel, [int[]]$color) {
    if ($pixel -eq [uint32]::MaxValue) { return $false }
    $distance = [Math]::Abs(($pixel -band 255) - $color[0]) +
        [Math]::Abs((($pixel -shr 8) -band 255) - $color[1]) +
        [Math]::Abs((($pixel -shr 16) -band 255) - $color[2])
    return ($distance -le 65)
}
function Test-BothPixels([int[]]$color) {
    return (Test-Color ([LiveDeskPixel]::Read($x1, $y1)) $color) -and
        (Test-Color ([LiveDeskPixel]::Read($x2, $y2)) $color)
}
function Test-Wallpaper {
    return (Test-BothPixels @(228,40,52)) -or (Test-BothPixels @(35,208,83)) -or (Test-BothPixels @(38,96,231))
}
function Wait-ForWallpaper([int]$timeoutMs) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        if (Test-Wallpaper) { return $clock.ElapsedMilliseconds }
        Start-Sleep -Milliseconds 5
    } while ($clock.ElapsedMilliseconds -lt $timeoutMs)
    return -1
}

$report = Join-Path ([IO.Path]::GetTempPath()) ('LiveDesk-Flicker-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
$area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$x1 = $area.Left + [int]($area.Width * 0.62)
$y1 = $area.Top + [int]($area.Height * 0.56)
$x2 = $area.Left + [int]($area.Width * 0.76)
$y2 = $area.Top + [int]($area.Height * 0.68)
$coverColor = @(245,235,223)
$cover = [Windows.Forms.Form]::new()
$cover.Text = 'LiveDesk desktop reveal test'
$cover.StartPosition = 'Manual'
$cover.Bounds = $area
$cover.BackColor = [Drawing.Color]::FromArgb($coverColor[0], $coverColor[1], $coverColor[2])
$cover.WindowState = 'Maximized'

try {
    "Windows=$([Environment]::OSVersion.Version); cycles=$Cycles; thresholdMs=$ThresholdMs; sampling=($x1,$y1),($x2,$y2)" |
        Set-Content -LiteralPath $report -Encoding UTF8
    Write-Host 'Apply the bundled MP4, GIF or HTML test wallpaper to the primary monitor.'
    Write-Host 'Press Enter, minimize this terminal within 8 seconds, and do not touch the keyboard or mouse during the test.'
    [void](Read-Host)
    Start-Sleep -Seconds 8
    if ((Wait-ForWallpaper 2000) -lt 0) { throw 'Test colors are not visible before cycling. Check the wallpaper assignment and close overlapping windows.' }
    $failed = 0
    for ($i = 1; $i -le $Cycles; $i++) {
        $cover.WindowState = 'Maximized'
        $cover.Show()
        $cover.Activate()
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 450
        [Windows.Forms.Application]::DoEvents()
        if (-not (Test-BothPixels $coverColor)) { throw "Cycle ${i}: the foreground test window did not cover the sample points." }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $cover.WindowState = 'Minimized'
        [Windows.Forms.Application]::DoEvents()
        $reveal = Wait-ForWallpaper 1500
        $total = if ($reveal -ge 0) { $clock.ElapsedMilliseconds } else { -1 }
        if ($total -lt 0 -or $total -ge $ThresholdMs) { $failed++ }
        "cycle=$i first_wallpaper_pixels_ms=$total" | Add-Content -LiteralPath $report -Encoding UTF8
        Write-Progress -Activity 'LiveDesk desktop reveal test' -PercentComplete ($i * 100 / $Cycles)
        Start-Sleep -Milliseconds 120
    }
    "cycles_outside_target=$failed/$Cycles (first visible colors; does not measure video motion or guarantee absence of sub-sample flicker)" |
        Add-Content -LiteralPath $report -Encoding UTF8
    if ($failed -gt 0) { throw "$failed of $Cycles cycles missed the visibility target." }
}
catch {
    "error=$($_.Exception.Message)" | Add-Content -LiteralPath $report -Encoding UTF8
    throw
}
finally {
    $cover.Dispose()
    Write-Host "Report: $report"
}
