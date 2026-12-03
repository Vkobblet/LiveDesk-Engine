param([string]$Application)
$ErrorActionPreference = 'Stop'
if (-not $Application) {
    $paths = @(
        (Join-Path $PSScriptRoot 'Portable\app\LiveDeskEngine.exe'),
        (Join-Path $PSScriptRoot 'Portable\LiveDeskEngine.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\LiveDeskEngine\app\LiveDeskEngine.exe')
    )
    $Application = $paths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $Application -or -not (Test-Path -LiteralPath $Application)) {
    throw 'Install LiveDesk Engine 1.4 or extract its portable edition first.'
}
Start-Process -FilePath $Application -ArgumentList '--desktop-test'
