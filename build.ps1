<#
.SYNOPSIS
    Builds RXShade for release.

.DESCRIPTION
    Produces two things in dist\:

      dist\app\           normal folder build. Ships inside the installer.
                          Extracts nothing at runtime, so it starts for a
                          standard user on any machine.
      dist\RXShade.exe    one-file portable build. Unpacks its native libraries
                          into %TEMP% at launch, so it can fail on locked-down
                          machines. Convenience only.

    The installer is built from dist\app on purpose. Installing the one-file exe
    would keep the %TEMP% unpack at every launch, which is what made 1.0.3 need
    administrator rights on some machines.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SelfTest        # build, then run the pipeline benchmark
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDir = "$PSScriptRoot\dist",
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\RXShade\RXShade.csproj'
$folderDir = Join-Path $OutputDir 'app'
$dotnet = $null
$localDotnet = Join-Path $PSScriptRoot 'dist\sdk\dotnet.exe'
$systemDotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$candidates = @($localDotnet)
if ($systemDotnet) { $candidates += $systemDotnet.Source }
foreach ($candidate in $candidates) {
    if (-not (Test-Path $candidate)) { continue }
    $sdkVersion = & $candidate --version 2>$null
    if ($LASTEXITCODE -eq 0 -and "$sdkVersion" -match '^10\.0\.\d+$') {
        $dotnet = $candidate
        break
    }
}
if (-not $dotnet) {
    throw 'The .NET 10 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 or extract the official Windows x64 SDK to dist\sdk, then run build.ps1 again.'
}
Write-Host "Using .NET SDK $sdkVersion ($dotnet)"

Write-Host 'RXShade build - CortexDev' -ForegroundColor Cyan
Write-Host ('-' * 40)

# Clean the folder build so a stale DLL from an older publish cannot be shipped.
if (Test-Path $folderDir) { Remove-Item $folderDir -Recurse -Force }

# These are also set in the csproj, but they MUST be repeated here: since
# .NET 6, "dotnet publish" forces SelfContained=false unless -r or
# --self-contained appears on the command line, silently overriding the
# project property and producing a framework-dependent 9 MB exe instead.
& $dotnet publish $project `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -o $OutputDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "Single-file publish failed with exit code $LASTEXITCODE." }

$exe = Join-Path $OutputDir 'RXShade.exe'
if (-not (Test-Path $exe)) { throw "Expected executable not found at $exe" }

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)

# A self-contained WPF single-file build is ~75 MB; anything near 10 MB means
# the runtime was not bundled and the exe will not run without .NET installed.
if ($sizeMb -lt 40) {
    throw "Published exe is only $sizeMb MB - the .NET runtime was not bundled. Publish is not self-contained."
}

Write-Host ''
Write-Host "Portable: $exe  ($sizeMb MB)" -ForegroundColor Green

# ---- Folder build (what the installer ships) -------------------------------
Write-Host ''
Write-Host 'Publishing folder build...' -ForegroundColor Cyan

& $dotnet publish $project `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -o $folderDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "Folder publish failed with exit code $LASTEXITCODE." }

$folderExe = Join-Path $folderDir 'RXShade.exe'
if (-not (Test-Path $folderExe)) { throw "Expected executable not found at $folderExe" }

# The folder build must NOT contain the bundled runtime single file, otherwise
# we would just be shipping the extracting build again under a new name.
$native = Get-ChildItem $folderDir -Filter 'PresentationNative_cor3.dll' -ErrorAction SilentlyContinue
if (-not $native) {
    throw "Folder build has no PresentationNative_cor3.dll - it was published as single-file, not as a folder."
}

$folderMb = [math]::Round((Get-ChildItem $folderDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Host "Folder:   $folderDir  ($folderMb MB, no runtime unpack)" -ForegroundColor Green
Write-Host ''
Write-Host 'Now compile the installer with installer\RXShade.iss - it packs dist\app.' -ForegroundColor Cyan

if ($SelfTest) {
    Write-Host ''
    Write-Host 'Running pipeline self-test...' -ForegroundColor Cyan
    & $folderExe --selftest 3
}
