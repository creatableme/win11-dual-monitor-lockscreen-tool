# Build the offline installer prototype.
# Payloads live under work\ (not committed): main app publish output, Microzello
# installed-build payload, VoidVolker 1.0.1.993 extracted payload, and the
# .NET 9 Desktop Runtime installer.

[CmdletBinding()]
param(
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repo 'dist'
}

$payload = Join-Path $repo 'work\offline-installer\payload'
$appOut = Join-Path $payload 'app'
$microSrc = Join-Path $repo 'work\vendor\microzello-payload'
$voidSrc = Join-Path $repo 'work\vendor\voidvolker\1.0.1.993'
$runtimeSrc = Join-Path $repo 'work\vendor\runtime\windowsdesktop-runtime-9.0.23-win-x64.exe'
$scriptSrc = Join-Path $repo 'installer\scripts\install-components.ps1'
$iss = Join-Path $repo 'installer\DualLockScreen.iss'

$expectedMicroSha = 'daf0a36de927a9db8b11b4f385baf21d3d4b6830eec491b5f17b0bb9e173c865'
$expectedRuntimeSha = 'eefb60bd0f3fb33c0787074cebc0467ffba32bcb01088613121649fc3bdb4a27'

if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force -Path $payload, $appOut | Out-Null

Write-Host '[1/5] publish main app (self-contained single file)...'
dotnet publish (Join-Path $repo 'src\DualLockScreen.Gui\DualLockScreen.Gui.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -o $appOut
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }
if (-not (Test-Path (Join-Path $appOut 'DualLockScreen.exe'))) { throw 'DualLockScreen.exe was not published.' }

Write-Host '[2/5] copy Microzello payload...'
$microOut = Join-Path $payload 'microzello'
New-Item -ItemType Directory -Force -Path $microOut | Out-Null
Copy-Item (Join-Path $microSrc '*') $microOut -Force
$microSha = (Get-FileHash (Join-Path $microOut 'LockScreenWallpaper.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
if ($microSha -ne $expectedMicroSha) { throw "Microzello payload SHA mismatch: $microSha" }

Write-Host '[3/5] copy VoidVolker payload and runtime...'
$voidOut = Join-Path $payload 'voidvolker'
New-Item -ItemType Directory -Force -Path $voidOut | Out-Null
Copy-Item (Join-Path $voidSrc '*') $voidOut -Recurse -Force
$voidVersion = (Get-Item (Join-Path $voidOut 'LockScreen.exe')).VersionInfo.FileVersion
if ($voidVersion -ne '1.0.1.993') { throw "Unexpected VoidVolker version: $voidVersion" }

$runtimeOut = Join-Path $payload 'runtime'
New-Item -ItemType Directory -Force -Path $runtimeOut | Out-Null
Copy-Item $runtimeSrc $runtimeOut -Force
$runtimeSha = (Get-FileHash (Join-Path $runtimeOut (Split-Path $runtimeSrc -Leaf)) -Algorithm SHA256).Hash.ToLowerInvariant()
if ($runtimeSha -ne $expectedRuntimeSha) { throw "Runtime payload SHA mismatch: $runtimeSha" }

$scriptsOut = Join-Path $payload 'scripts'
New-Item -ItemType Directory -Force -Path $scriptsOut | Out-Null
Copy-Item $scriptSrc $scriptsOut -Force

Write-Host '[4/5] compile Inno Setup installer...'
$iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) {
    $iscc = Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'
}
if (-not (Test-Path $iscc)) {
    $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
}
if (-not (Test-Path $iscc)) { throw 'ISCC.exe not found. Install Inno Setup 6.' }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
& $iscc $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit $LASTEXITCODE)" }

Write-Host '[5/5] hash...'
$setup = Join-Path $OutputDir 'DualLockScreen-Setup-0.2.0-win-x64-offline.exe'
if (-not (Test-Path $setup)) { throw "Installer not found: $setup" }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
$hashFile = Join-Path $OutputDir 'DualLockScreen-Setup-0.2.0-win-x64-offline.sha256.txt'
"$hash *$(Split-Path $setup -Leaf)" | Set-Content -Path $hashFile -Encoding ascii

Write-Host ''
Write-Host "SETUP: $setup"
Write-Host "SIZE : $sizeMb MB"
Write-Host "SHA  : $hash"
