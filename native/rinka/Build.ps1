param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -and $env:OS -ne 'Windows_NT') { throw 'MSVC Windows x64 is required.' }
$Destination = [IO.Path]::GetFullPath($Destination)
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('livedesk-rinka-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch, $Destination -Force | Out-Null
$archive = Join-Path $scratch 'source.zip'
$source = Join-Path $scratch 'rinka-0.1.0'
try {
    Invoke-WebRequest 'https://codeload.github.com/zaroc-dev/rinka/zip/refs/tags/0.1.0' -OutFile $archive
    $expected = 'DC7A22CC58CC0939D47C10C93C08D319ADC9D2DACCD4B1BB76BE5DD8E35C633F'
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $expected) { throw 'Rinka source archive SHA-256 mismatch.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $scratch
    Push-Location $source
    try {
        $patch = Join-Path $scratch 'confine-assets-lf.patch'
        $patchText = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'confine-assets.patch')).Replace("`r`n", "`n")
        [IO.File]::WriteAllText($patch, $patchText, [Text.UTF8Encoding]::new($false))
        git -c core.autocrlf=false apply --whitespace=nowarn $patch
        if ($LASTEXITCODE -ne 0) { throw 'Rinka asset safety patch failed.' }
        cargo test --locked -p rinka-import
        if ($LASTEXITCODE -ne 0) { throw 'Rinka import tests failed.' }
        cargo test --locked -p rinka-engine --test render_output --test scene_blend -- --nocapture
        if ($LASTEXITCODE -ne 0) { throw 'Rinka render tests failed.' }
        cargo test --locked --release -p rinka-host native_preview_draws_scene_instead_of_the_black_fallback -- --nocapture
        if ($LASTEXITCODE -ne 0) { throw 'Rinka native preview regression failed.' }
        cargo build --locked --release -p rinka-host
        if ($LASTEXITCODE -ne 0) { throw 'Rinka host build failed.' }
        Copy-Item 'target/release/rinka-host.exe' -Destination $Destination
        Copy-Item 'LICENSE' -Destination (Join-Path $Destination 'Rinka-LICENSE.txt')
    } finally { Pop-Location }
    Copy-Item $archive -Destination (Join-Path $Destination 'rinka-0.1.0-source.zip')
    Copy-Item (Join-Path $PSScriptRoot 'confine-assets.patch') -Destination $Destination
    Copy-Item (Join-Path $PSScriptRoot 'Build.ps1') -Destination $Destination
} finally {
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
