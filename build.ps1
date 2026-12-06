[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()][string]$Configuration = 'Release',
    [string]$MakeNsis,
    [string]$OfflineWebViewInstaller,
    [string]$WebViewBootstrapper,
    [string]$Version,
    [switch]$GoogleDrivePackage,
    [switch]$CiPreview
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
    throw "Недопустимая версия сборки: $Version"
}
$numericVersion = (($Version -split '-')[0] + '.0')
$setup = Join-Path $dist "LiveDeskEngine_${Version}_Setup.exe"
$archive = Join-Path $dist "LiveDeskEngine_v${Version}.zip"
if ($GoogleDrivePackage) {
    $setup = Join-Path $dist "LiveDeskEngine_${Version}_Online_Setup.exe"
    $archive = Join-Path $dist "LiveDeskEngine_v${Version}_GoogleDrive.zip"
}
if ($CiPreview -and -not $GoogleDrivePackage) {
    $setup = Join-Path $dist "LiveDeskEngine_${Version}_Offline_Setup.exe"
    $archive = Join-Path $dist "LiveDeskEngine_v${Version}_Offline.zip"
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
    if ($CiPreview) {
        $actualSha = (& git rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $actualSha -notmatch '^[0-9a-f]{40}$' -or $actualSha -cne $env:GITHUB_SHA) {
            throw 'Preview source SHA does not match the GitHub Actions checkout.'
        }
        if ($env:GITHUB_RUN_ID -notmatch '^[0-9]+$' -or $env:GITHUB_RUN_ATTEMPT -notmatch '^[0-9]+$' -or
            $env:GITHUB_REPOSITORY -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$' -or
            $env:GITHUB_SERVER_URL -notmatch '^https://[^/]+$') {
            throw 'Missing or invalid GitHub Actions build identity.'
        }
    }
    $bootstrap = Get-VerifiedWebView $WebViewBootstrapper 'https://go.microsoft.com/fwlink/?linkid=2124703' 'MicrosoftEdgeWebview2Setup.exe'
    $project = Join-Path $root 'LiveDeskEngine/LiveDeskEngine.csproj'
    $publishArguments = @(
        'publish', $project, '-c', $Configuration, '-r', 'win-x64',
        '--self-contained', 'true', '-p', "Version=$Version", '-o', $publish
    )
    Invoke-Checked -Program 'dotnet' -Arguments $publishArguments
    if ($CiPreview) {
        $app = Join-Path $publish 'LiveDeskEngine.dll'
        $appVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($app).ProductVersion
        if ($appVersion -cne "$Version+$actualSha") {
            throw "Preview application version '$appVersion' does not match the packaged checkout '$Version+$actualSha'."
        }
    }
    $diagnosticArguments = @(
        'publish', 'DesktopDiagnostic/DesktopDiagnostic.csproj', '-c', $Configuration,
        '-r', 'win-x64', '--self-contained', 'true', '-p', "Version=$Version", '-o', $diagnostics
    )
    Invoke-Checked -Program 'dotnet' -Arguments $diagnosticArguments
    Copy-Item -LiteralPath (Join-Path $diagnostics 'DesktopDiagnostic.exe') -Destination $dist -Force
    Copy-Item -LiteralPath 'DesktopDiagnostic/README.md' -Destination (Join-Path $package 'DesktopDiagnostic.md')
    $nsisArguments = @("/DOUTPUT=$setup", "/DPUBLISH=$publish", "/DAPP_VERSION=$Version", "/DAPP_VERSION_NUM=$numericVersion")
    if ($GoogleDrivePackage) {
        $runtimePayload = $bootstrap
        $nsisArguments += @('/DONLINE_PACKAGE', "/DWEBVIEW=$bootstrap")
        Copy-Item -LiteralPath 'installer/Portable.cmd' -Destination $package
    } else {
        $offline = Get-VerifiedWebView $OfflineWebViewInstaller 'https://go.microsoft.com/fwlink/?linkid=2124701' 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
        $runtimePayload = $offline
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
    if ($CiPreview) {
        $installerHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash.ToLowerInvariant()
        $buildInfo = [ordered]@{
            gitSha = $actualSha
            runId = $env:GITHUB_RUN_ID
            runAttempt = $env:GITHUB_RUN_ATTEMPT
            runUrl = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/attempts/$env:GITHUB_RUN_ATTEMPT"
            architecture = 'win-x64'
            version = $Version
            installerKind = $(if ($GoogleDrivePackage) { 'online-bootstrapper' } else { 'offline-runtime' })
            installerName = Split-Path -Leaf $setup
            installerSha256 = $installerHash
            webView2PayloadSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $runtimePayload).Hash.ToLowerInvariant()
        }
        $buildInfoJson = $buildInfo | ConvertTo-Json
        $buildInfoJson | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $package 'BUILD-INFO.json')
    }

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
        if ($CiPreview) {
            $entry = $verification.GetEntry('BUILD-INFO.json')
            if (-not $entry) { throw 'Preview archive is missing BUILD-INFO.json.' }
            $reader = [IO.StreamReader]::new($entry.Open())
            try {
                if ($reader.ReadToEnd().TrimEnd() -cne $buildInfoJson) { throw 'Preview build identity changed during packaging.' }
            } finally { $reader.Dispose() }
            $setupStream = $verification.GetEntry('Setup.exe').Open()
            try {
                if ((Get-FileHash -InputStream $setupStream -Algorithm SHA256).Hash.ToLowerInvariant() -cne $installerHash) {
                    throw 'Packaged setup differs from the standalone installer.'
                }
            } finally { $setupStream.Dispose() }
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
    if ($CiPreview) {
        $buildInfoJson | Set-Content -Encoding UTF8 -LiteralPath "$setup.build-info.json"
        "$installerHash  $(Split-Path -Leaf $setup)" | Set-Content -Encoding ASCII -LiteralPath "$setup.sha256"
        Write-Host "Preview $($buildInfo.installerKind) · $actualSha · $($buildInfo.runUrl)"
    }
    Get-Item -LiteralPath $setup, $archive
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $work -Recurse -Force
}
