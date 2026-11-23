# Build the Windows 11 x64 offline installer (single EXE).
#
# Component sources are pinned:
#   Microzello  f00973029b9195766e02167783a4f2e4f6422ef0
#   VoidVolker  1.0.1.993 / 12e69edbc769bc3c1cc06981a84ad3bd520e2691
#
# Both are rebuilt with the .NET 10 SDK (target framework patched only).
# The official VoidVolker 7z is hash-checked before its LogonService is used.
# Every staged payload file is listed in checksums.sha256; the installer
# verifies that manifest before touching the system.

[CmdletBinding()]
param(
    [string]$OutputDir = ""
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repo 'dist'
}

$microCommit = 'f00973029b9195766e02167783a4f2e4f6422ef0'
$voidCommit = '12e69edbc769bc3c1cc06981a84ad3bd520e2691'
$expectedVoid7zSha = '41a2519d0c8b365595d13480eeb154de01af13c89686b69bbdf781addc58ae3b'
$expectedRuntimeSha = 'e61b030c1673edfa3c0844502eff83198c46af9e7df70dfc6e2efc5b11ea513a'
$runtimeFile = 'windowsdesktop-runtime-10.0.15-win-x64.exe'

$vendor = Join-Path $repo 'work\vendor'
$microSrc = Join-Path $vendor 'src-microzello'
$voidSrc = Join-Path $vendor 'src-voidvolker'
$void7z = Join-Path $vendor 'voidvolker\LockScreen.x64.7z'
$voidOfficial = Join-Path $vendor 'voidvolker\1.0.1.993'
$runtimeSrc = Join-Path $vendor "runtime10\$runtimeFile"
$sevenZip = Join-Path $repo 'work\tools\7zr.exe'

$payload = Join-Path $repo 'work\offline-installer\payload'
$appOut = Join-Path $payload 'app'
$microOut = Join-Path $payload 'microzello'
$voidOut = Join-Path $payload 'voidvolker'
$runtimeOut = Join-Path $payload 'runtime'
$licensesOut = Join-Path $payload 'licenses'
$noticesOut = Join-Path $payload 'notices'
$scriptsOut = Join-Path $payload 'scripts'
$iss = Join-Path $repo 'installer\DualLockScreen.iss'

function Get-Sha256([string]$path) {
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Ensure-Repo([string]$dir, [string]$url, [string]$commit) {
    if (-not (Test-Path (Join-Path $dir '.git'))) {
        Write-Host "  cloning $url"
        git clone --quiet $url $dir
        if ($LASTEXITCODE -ne 0) { throw "git clone failed for $url" }
    }
    git -C $dir fetch --quiet --all --tags
    git -C $dir checkout --quiet -f $commit
    if ($LASTEXITCODE -ne 0) { throw "git checkout $commit failed in $dir" }
    $head = (git -C $dir rev-parse HEAD).Trim()
    if ($head -ne $commit) { throw "Unexpected HEAD in ${dir}: $head (expected $commit)" }
    Write-Host "  $dir at $head"
}

function Set-TargetFramework([string]$path, [string]$from, [string]$to) {
    $text = Get-Content -Path $path -Raw -Encoding UTF8
    if ($text -match [regex]::Escape($to)) { return }
    if ($text -notmatch [regex]::Escape($from)) {
        throw "Target framework '$from' not found in $path"
    }
    $text = $text -replace [regex]::Escape($from), $to
    [IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "  patched target framework in $path"
}

function Assert-File([string]$path) {
    if (-not (Test-Path $path)) { throw "Expected file is missing: $path" }
}

Write-Host '[1/8] checking pinned component sources...'
Ensure-Repo $microSrc 'https://github.com/Microzello/win11-lockscreen-wallpaper.git' $microCommit
Ensure-Repo $voidSrc 'https://github.com/VoidVolker/LockScreen.git' $voidCommit

# Microzello 的托盘集成改动保存在仓库内补丁中；checkout -f 后重新应用，
# 保证任何一次重建都不会丢失修改。
$microPatch = Join-Path $repo 'installer\patches\microzello-tray.patch'
if (-not (Test-Path $microPatch)) { throw "Microzello patch is missing: $microPatch" }
# checkout -f 只还原已跟踪文件，补丁新增的文件会以未跟踪状态残留；
# 先清掉源目录里的未跟踪文件，保证每次重建都从干净源码开始。
git -C $microSrc clean -fdq -- src/LockScreenWallpaper
if ($LASTEXITCODE -ne 0) { throw "git clean failed in $microSrc" }
git -C $microSrc apply --check $microPatch
if ($LASTEXITCODE -ne 0) { throw "Microzello patch does not apply to $microCommit" }
git -C $microSrc apply $microPatch
if ($LASTEXITCODE -ne 0) { throw "git apply failed for $microPatch" }
Write-Host "  applied $(Split-Path -Leaf $microPatch)"

foreach ($project in @('Src\Lib\Lib.csproj', 'Src\LockScreen\LockScreen.csproj', 'Src\Wallpaper\Wallpaper.csproj')) {
    Set-TargetFramework (Join-Path $voidSrc $project) 'net9.0-windows7.0' 'net10.0-windows'
}

Write-Host '[2/8] verifying official VoidVolker archive before extraction...'
Assert-File $void7z
$void7zSha = Get-Sha256 $void7z
if ($void7zSha -ne $expectedVoid7zSha) {
    throw "VoidVolker 7z SHA mismatch: $void7zSha"
}
Write-Host "  official 7z SHA-256 OK: $void7zSha"

if (-not (Test-Path (Join-Path $voidOfficial 'LogonService\LogonService.exe'))) {
    Write-Host '  extracting official archive...'
    Assert-File $sevenZip
    New-Item -ItemType Directory -Force -Path $voidOfficial | Out-Null
    & $sevenZip x $void7z "-o$voidOfficial" -y | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "7zr extraction failed (exit $LASTEXITCODE)" }
}
Assert-File (Join-Path $voidOfficial 'LogonService\LogonService.exe')

Write-Host '[3/8] building components with .NET 10...'
$microBuild = Join-Path $repo 'work\offline-installer\build\microzello'
$voidBuild = Join-Path $repo 'work\offline-installer\build\voidvolker'
Remove-Item $microBuild, $voidBuild -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish (Join-Path $microSrc 'src\LockScreenWallpaper\LockScreenWallpaper.csproj') `
    -c Release -r win-x64 --self-contained false -p:DebugType=none -o $microBuild
if ($LASTEXITCODE -ne 0) { throw "Microzello build failed (exit $LASTEXITCODE)" }

dotnet publish (Join-Path $voidSrc 'Src\LockScreen\LockScreen.csproj') `
    -c Release -p:Platform=x64 -r win-x64 --self-contained false -p:DebugType=none -o $voidBuild
if ($LASTEXITCODE -ne 0) { throw "VoidVolker build failed (exit $LASTEXITCODE)" }

Assert-File (Join-Path $microBuild 'LockScreenWallpaper.exe')
Assert-File (Join-Path $voidBuild 'LockScreen.exe')
Assert-File (Join-Path $voidBuild 'Wallpaper.exe')

Write-Host '[4/8] publishing main app (self-contained single file)...'
if (Test-Path $payload) { Remove-Item $payload -Recurse -Force }
New-Item -ItemType Directory -Force -Path $payload, $appOut | Out-Null

dotnet publish (Join-Path $repo 'src\DualLockScreen.Gui\DualLockScreen.Gui.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -o $appOut
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }
Assert-File (Join-Path $appOut 'DualLockScreen.exe')

Write-Host '[5/8] staging payload...'
New-Item -ItemType Directory -Force -Path $microOut, $voidOut, $runtimeOut, $licensesOut, $noticesOut, $scriptsOut | Out-Null

Copy-Item (Join-Path $microBuild 'LockScreenWallpaper.exe') $microOut -Force
Copy-Item (Join-Path $microBuild 'LockScreenWallpaper.dll') $microOut -Force
Copy-Item (Join-Path $microBuild 'LockScreenWallpaper.runtimeconfig.json') $microOut -Force

Copy-Item (Join-Path $voidBuild '*') $voidOut -Recurse -Force
Get-ChildItem -Path $voidOut -Recurse -File -Filter '*.pdb' | Remove-Item -Force
Copy-Item (Join-Path $voidOfficial 'LogonService') $voidOut -Recurse -Force

Copy-Item (Join-Path $vendor "runtime10\$runtimeFile") $runtimeOut -Force
Copy-Item (Join-Path $repo 'installer\licenses\*') $licensesOut -Force
Copy-Item (Join-Path $repo 'installer\THIRD-PARTY-NOTICES.txt') $noticesOut -Force
Copy-Item (Join-Path $repo 'installer\scripts\install-components.ps1') $scriptsOut -Force
Copy-Item (Join-Path $repo 'installer\scripts\uninstall-components.ps1') $scriptsOut -Force

$runtimeStaged = Join-Path $runtimeOut $runtimeFile
Assert-File $runtimeStaged
$runtimeSha = Get-Sha256 $runtimeStaged
if ($runtimeSha -ne $expectedRuntimeSha) { throw "Runtime payload SHA mismatch: $runtimeSha" }

foreach ($required in @(
    (Join-Path $microOut 'LockScreenWallpaper.exe'),
    (Join-Path $voidOut 'LockScreen.exe'),
    (Join-Path $voidOut 'Wallpaper.exe'),
    (Join-Path $voidOut 'LogonService\LogonService.exe'),
    (Join-Path $licensesOut 'Microzello-LICENSE.txt'),
    (Join-Path $licensesOut 'VoidVolker-LICENSE.txt'),
    (Join-Path $noticesOut 'THIRD-PARTY-NOTICES.txt'),
    (Join-Path $scriptsOut 'install-components.ps1'),
    (Join-Path $scriptsOut 'uninstall-components.ps1')
)) {
    Assert-File $required
}

$voidVersion = (Get-Item (Join-Path $voidOut 'LockScreen.exe')).VersionInfo.FileVersion
if ($voidVersion -ne '1.0.1.993') { throw "Unexpected VoidVolker version: $voidVersion" }
$microVersion = (Get-Item (Join-Path $microOut 'LockScreenWallpaper.exe')).VersionInfo.FileVersion
if ($microVersion -ne '1.0.1.999') { throw "Unexpected Microzello tray version: $microVersion (patch not applied?)" }
$microRuntime = Get-Content (Join-Path $microOut 'LockScreenWallpaper.runtimeconfig.json') -Raw
if ($microRuntime -notmatch '"tfm":\s*"net10\.0"') { throw 'Microzello is not a net10.0 build.' }
$voidRuntime = Get-Content (Join-Path $voidOut 'LockScreen.runtimeconfig.json') -Raw
if ($voidRuntime -notmatch '"tfm":\s*"net10\.0"') { throw 'VoidVolker is not a net10.0 build.' }

Write-Host '[6/8] writing checksum manifest...'
$manifestPath = Join-Path $payload 'checksums.sha256'
$manifestLines = New-Object System.Collections.Generic.List[string]
foreach ($file in @(Get-ChildItem -Path $payload -Recurse -File | Sort-Object FullName)) {
    $relative = $file.FullName.Substring($payload.Length).TrimStart('\')
    $manifestLines.Add("$(Get-Sha256 $file.FullName)  $relative")
}
$manifestLines | Set-Content -Path $manifestPath -Encoding UTF8
if ($manifestLines.Count -lt 20) { throw "Checksum manifest looks too short: $($manifestLines.Count) entries" }
Write-Host "  $($manifestLines.Count) files listed."

Write-Host '[7/8] compiling Inno Setup installer...'
$iscc = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
if (-not (Test-Path $iscc)) { $iscc = Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe' }
if (-not (Test-Path $iscc)) { $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe' }
if (-not (Test-Path $iscc)) { throw 'ISCC.exe not found. Install Inno Setup 6.' }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
& $iscc $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit $LASTEXITCODE)" }

Write-Host '[8/8] hashing installer...'
$setup = Join-Path $OutputDir 'DualLockScreen-Setup-0.3.5-win-x64-offline.exe'
Assert-File $setup
$hash = Get-Sha256 $setup
$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
$hashFile = Join-Path $OutputDir 'DualLockScreen-Setup-0.3.5-win-x64-offline.sha256.txt'
"$hash *$(Split-Path $setup -Leaf)" | Set-Content -Path $hashFile -Encoding ascii

Write-Host ''
Write-Host "Microzello commit : $microCommit (net10.0 rebuild)"
Write-Host "VoidVolker commit : $voidCommit (tag 1.0.1.993, net10.0 rebuild)"
Write-Host "Runtime           : .NET 10.0.15 Desktop x64"
Write-Host "Payload files     : $($manifestLines.Count) (checksums.sha256)"
Write-Host "SETUP             : $setup"
Write-Host "SIZE              : $sizeMb MB"
Write-Host "SHA               : $hash"
