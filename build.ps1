[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()][string]$Configuration = 'Release',
    [string]$MakeNsis,
    [string]$OfflineWebViewInstaller,
    [string]$WebViewBootstrapper,
    [string]$Version,
    [switch]$GoogleDrivePackage
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$root = $PSScriptRoot
$work = Join-Path $root ('.build/' + [Guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$package = Join-Path $work 'package'
$diagnostics = Join-Path $work 'diagnostics'
$dist = Join-Path $root 'dist'
if (-not $Version) {
    [xml]$projectMetadata = Get-Content -LiteralPath (Join-Path $root 'LiveDeskEngine/LiveDeskEngine.csproj')
    $Version = [string]$projectMetadata.Project.PropertyGroup.Version
}
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?\z') {
$setup = Join-Path $dist "LiveDeskEngine_${Version}_Setup.exe"
$archive = Join-Path $dist "LiveDeskEngine_v${Version}.zip"
if ($GoogleDrivePackage) {
    $setup = Join-Path $dist "LiveDeskEngine_${Version}_Online_Setup.exe"
    $archive = Join-Path $dist "LiveDeskEngine_v${Version}_GoogleDrive.zip"
}

if (-not $MakeNsis) {
    $command = Get-Command makensis -ErrorAction SilentlyContinue
    if ($command) { $MakeNsis = $command.Source }
    else {
        $candidate = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe'
        if (Test-Path $candidate) { $MakeNsis = $candidate }
    }
}
if (-not $MakeNsis) { throw 'Установите NSIS 3 и укажите путь к makensis.exe через -MakeNsis.' }

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program завершился с кодом $LASTEXITCODE" }
}

function Get-VerifiedWebView([string]$InputFile, [string]$Url, [string]$FileName) {
    if ($InputFile) { $file = (Resolve-Path $InputFile).Path }
    else {
        $file = Join-Path $work $FileName
        Invoke-WebRequest -Uri $Url -OutFile $file
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft Corporation') {
        throw "Не удалось подтвердить цифровую подпись Microsoft для $file"
    }
    return $file
}

New-Item -ItemType Directory -Force -Path $publish, $package, $dist | Out-Null
Push-Location $root
try {
    $bootstrap = Get-VerifiedWebView $WebViewBootstrapper 'https://go.microsoft.com/fwlink/?linkid=2124703' 'MicrosoftEdgeWebview2Setup.exe'
    $project = Join-Path $root 'LiveDeskEngine/LiveDeskEngine.csproj'
    Invoke-Checked 'dotnet' @('publish', $project, '-c', $Configuration, '-r', 'win-x64',
        '--self-contained', 'true', '-p:Version=' + $Version, '-o', $publish)
    Invoke-Checked 'dotnet' @('publish', 'DesktopDiagnostic/DesktopDiagnostic.csproj', '-c', $Configuration,
        '-r', 'win-x64', '--self-contained', 'true', '-p:Version=' + $Version, '-o', $diagnostics)
    Copy-Item -LiteralPath (Join-Path $diagnostics 'DesktopDiagnostic.exe') -Destination $dist -Force
    Copy-Item -LiteralPath 'DesktopDiagnostic/README.md' -Destination (Join-Path $package 'DesktopDiagnostic.md')
    $nsisArguments = @("/DOUTPUT=$setup", "/DPUBLISH=$publish", "/DAPP_VERSION=$Version", "/DAPP_VERSION_NUM=$numericVersion")
    if ($GoogleDrivePackage) {
        $nsisArguments += @('/DONLINE_PACKAGE', "/DWEBVIEW=$bootstrap")
        Copy-Item -LiteralPath 'installer/Portable.cmd' -Destination $package
    } else {
        $offline = Get-VerifiedWebView $OfflineWebViewInstaller 'https://go.microsoft.com/fwlink/?linkid=2124701' 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
        $nsisArguments += "/DWEBVIEW=$offline"
        $portable = Join-Path $package 'Portable'
        Copy-Item -LiteralPath $publish -Destination $portable -Recurse
        New-Item -ItemType File -Path (Join-Path $portable 'portable.flag') | Out-Null
        $dependency = New-Item -ItemType Directory -Path (Join-Path $portable 'Dependencies')
        Copy-Item -LiteralPath $bootstrap -Destination (Join-Path $dependency.FullName 'MicrosoftEdgeWebview2Setup.exe')
    }
    $nsisArguments += (Join-Path $root 'installer/LiveDeskEngine.nsi')
    Invoke-Checked $MakeNsis $nsisArguments
    Copy-Item -LiteralPath 'CHANGELOG.md' -Destination $package
    Copy-Item -LiteralPath $setup -Destination (Join-Path $package 'Setup.exe')

    $source = New-Item -ItemType Directory -Path (Join-Path $package 'Source')
    Copy-Item -Path 'LiveDeskEngine', 'DesktopDiagnostic', 'installer', 'tests' -Destination $source.FullName -Recurse -Exclude 'bin','obj','node_modules'
    foreach ($generated in @('LiveDeskEngine/bin', 'LiveDeskEngine/obj', 'DesktopDiagnostic/bin', 'DesktopDiagnostic/obj', 'tests/LibrarySmoke/bin', 'tests/LibrarySmoke/obj', 'tests/node_modules')) {
        $generatedPath = Join-Path $source.FullName $generated
        if (Test-Path -LiteralPath $generatedPath) { Remove-Item -LiteralPath $generatedPath -Recurse -Force }
    }
    Copy-Item -Path 'README.md', 'README_RU.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'TESTING.md', 'CHANGELOG.md', 'TODO.md', 'PROGRESS.md', 'global.json', 'build.ps1', '.gitignore' -Destination $source.FullName
    Copy-Item -LiteralPath 'PROGRESS.md', 'TODO.md', 'installer/TestDesktop.ps1', 'installer/TestDesktop.cmd', 'installer/TestFlicker.ps1', 'installer/README_Flicker.md' -Destination $package
    Copy-Item -LiteralPath 'installer/README_Flicker.md' -Destination (Join-Path $package 'README.md')

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $temporary = Join-Path $work 'release.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $temporary, [IO.Compression.CompressionLevel]::Optimal, $false)
    $verification = [IO.Compression.ZipFile]::OpenRead($temporary)
    try {
        $expected = @('Setup.exe', 'Source/build.ps1', 'README.md', 'TestDesktop.cmd')
        if ($GoogleDrivePackage) { $expected += 'Portable.cmd' }
        else { $expected += @('Portable/LiveDeskEngine.exe', 'Portable/portable.flag') }
        foreach ($required in $expected) {
            if (-not $verification.GetEntry($required)) { throw "В архиве отсутствует $required" }
        }
        foreach ($entry in $verification.Entries) {
            $stream = $entry.Open()
            try { $stream.CopyTo([IO.Stream]::Null) } finally { $stream.Dispose() }
        }
    } finally {
        $verification.Dispose()
    }
    Move-Item -LiteralPath $temporary -Destination $archive -Force
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $archive)" | Set-Content -Encoding ASCII "$archive.sha256"
    Get-Item -LiteralPath $setup, $archive
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $work -Recurse -Force
}
) {
    throw "Недопустимая версия сборки: $Version"
}
$numericVersion = (($Version -split '-')[0] + '.0')
$setup = Join-Path $dist "LiveDeskEngine_${Version}_Setup.exe"
$archive = Join-Path $dist "LiveDeskEngine_v${Version}.zip"
if ($GoogleDrivePackage) {
    $setup = Join-Path $dist "LiveDeskEngine_${Version}_Online_Setup.exe"
    $archive = Join-Path $dist "LiveDeskEngine_v${Version}_GoogleDrive.zip"
}

if (-not $MakeNsis) {
    $command = Get-Command makensis -ErrorAction SilentlyContinue
    if ($command) { $MakeNsis = $command.Source }
    else {
        $candidate = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe'
        if (Test-Path $candidate) { $MakeNsis = $candidate }
    }
}
if (-not $MakeNsis) { throw 'Установите NSIS 3 и укажите путь к makensis.exe через -MakeNsis.' }

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program завершился с кодом $LASTEXITCODE" }
}

function Get-VerifiedWebView([string]$InputFile, [string]$Url, [string]$FileName) {
    if ($InputFile) { $file = (Resolve-Path $InputFile).Path }
    else {
        $file = Join-Path $work $FileName
        Invoke-WebRequest -Uri $Url -OutFile $file
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft Corporation') {
        throw "Не удалось подтвердить цифровую подпись Microsoft для $file"
    }
    return $file
}

New-Item -ItemType Directory -Force -Path $publish, $package, $dist | Out-Null
Push-Location $root
try {
    $bootstrap = Get-VerifiedWebView $WebViewBootstrapper 'https://go.microsoft.com/fwlink/?linkid=2124703' 'MicrosoftEdgeWebview2Setup.exe'
    $project = Join-Path $root 'LiveDeskEngine/LiveDeskEngine.csproj'
    Invoke-Checked 'dotnet' @('publish', $project, '-c', $Configuration, '-r', 'win-x64',
        '--self-contained', 'true', '-p:Version=' + $Version, '-o', $publish)
    Invoke-Checked 'dotnet' @('publish', 'DesktopDiagnostic/DesktopDiagnostic.csproj', '-c', $Configuration,
        '-r', 'win-x64', '--self-contained', 'true', '-p:Version=' + $Version, '-o', $diagnostics)
    Copy-Item -LiteralPath (Join-Path $diagnostics 'DesktopDiagnostic.exe') -Destination $dist -Force
    Copy-Item -LiteralPath 'DesktopDiagnostic/README.md' -Destination (Join-Path $package 'DesktopDiagnostic.md')
    $nsisArguments = @("/DOUTPUT=$setup", "/DPUBLISH=$publish")
    if ($GoogleDrivePackage) {
        $nsisArguments += @('/DONLINE_PACKAGE', "/DWEBVIEW=$bootstrap")
        Copy-Item -LiteralPath 'installer/Portable.cmd' -Destination $package
    } else {
        $offline = Get-VerifiedWebView $OfflineWebViewInstaller 'https://go.microsoft.com/fwlink/?linkid=2124701' 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
        $nsisArguments += "/DWEBVIEW=$offline"
        $portable = Join-Path $package 'Portable'
        Copy-Item -LiteralPath $publish -Destination $portable -Recurse
        New-Item -ItemType File -Path (Join-Path $portable 'portable.flag') | Out-Null
        $dependency = New-Item -ItemType Directory -Path (Join-Path $portable 'Dependencies')
        Copy-Item -LiteralPath $bootstrap -Destination (Join-Path $dependency.FullName 'MicrosoftEdgeWebview2Setup.exe')
    }
    $nsisArguments += (Join-Path $root 'installer/LiveDeskEngine.nsi')
    Invoke-Checked $MakeNsis $nsisArguments
    Copy-Item -LiteralPath 'CHANGELOG.md' -Destination $package
    Copy-Item -LiteralPath $setup -Destination (Join-Path $package 'Setup.exe')

    $source = New-Item -ItemType Directory -Path (Join-Path $package 'Source')
    Copy-Item -Path 'LiveDeskEngine', 'DesktopDiagnostic', 'installer', 'tests' -Destination $source.FullName -Recurse -Exclude 'bin','obj','node_modules'
    foreach ($generated in @('LiveDeskEngine/bin', 'LiveDeskEngine/obj', 'DesktopDiagnostic/bin', 'DesktopDiagnostic/obj', 'tests/LibrarySmoke/bin', 'tests/LibrarySmoke/obj', 'tests/node_modules')) {
        $generatedPath = Join-Path $source.FullName $generated
        if (Test-Path -LiteralPath $generatedPath) { Remove-Item -LiteralPath $generatedPath -Recurse -Force }
    }
    Copy-Item -Path 'README.md', 'README_RU.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'TESTING.md', 'CHANGELOG.md', 'TODO.md', 'PROGRESS.md', 'global.json', 'build.ps1', '.gitignore' -Destination $source.FullName
    Copy-Item -LiteralPath 'PROGRESS.md', 'TODO.md', 'installer/TestDesktop.ps1', 'installer/TestDesktop.cmd', 'installer/TestFlicker.ps1', 'installer/README_Flicker.md' -Destination $package
    Copy-Item -LiteralPath 'installer/README_Flicker.md' -Destination (Join-Path $package 'README.md')

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $temporary = Join-Path $work 'release.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $temporary, [IO.Compression.CompressionLevel]::Optimal, $false)
    $verification = [IO.Compression.ZipFile]::OpenRead($temporary)
    try {
        $expected = @('Setup.exe', 'Source/build.ps1', 'README.md', 'TestDesktop.cmd')
        if ($GoogleDrivePackage) { $expected += 'Portable.cmd' }
        else { $expected += @('Portable/LiveDeskEngine.exe', 'Portable/portable.flag') }
        foreach ($required in $expected) {
            if (-not $verification.GetEntry($required)) { throw "В архиве отсутствует $required" }
        }
        foreach ($entry in $verification.Entries) {
            $stream = $entry.Open()
            try { $stream.CopyTo([IO.Stream]::Null) } finally { $stream.Dispose() }
        }
    } finally {
        $verification.Dispose()
    }
    Move-Item -LiteralPath $temporary -Destination $archive -Force
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $archive)" | Set-Content -Encoding ASCII "$archive.sha256"
    Get-Item -LiteralPath $setup, $archive
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $work -Recurse -Force
}
