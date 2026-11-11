# Build the Windows 11 x64 portable ZIP (self-contained single file, bundles the .NET runtime).
#
# Usage (from anywhere):
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-portable.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-portable.ps1 -Version 0.1.0 -OutputDir D:\dist
#
# Output:
#   <OutputDir>\DualLockScreen-<Version>-win-x64-portable.zip
#   <OutputDir>\DualLockScreen-<Version>-win-x64-portable.sha256.txt

[CmdletBinding()]
param(
    [string]$Version = "0.1.0",
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path (Split-Path -Parent $repo) "dist"
}

$name = "DualLockScreen-$Version-win-x64-portable"
$publishDir = Join-Path $repo "work\portable\publish"
$stageDir = Join-Path $repo "work\portable\$name"
$zipPath = Join-Path $OutputDir "$name.zip"
$hashPath = Join-Path $OutputDir "$name.sha256.txt"

Write-Host "[1/4] publish (self-contained, single file)..."
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish (Join-Path $repo "src\DualLockScreen.Gui\DualLockScreen.Gui.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:Version=$Version `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

Write-Host "[2/4] assemble package contents..."
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

Copy-Item (Join-Path $publishDir "DualLockScreen.exe") (Join-Path $stageDir "DualLockScreen.exe")
Copy-Item (Join-Path $repo "docs\quickstart-zh.txt") (Join-Path $stageDir "快速上手.txt")
Copy-Item (Join-Path $repo "samples\sample-wallpaper-16x9.png") (Join-Path $stageDir "示例壁纸-16x9.png")
Copy-Item (Join-Path $repo "LICENSE") (Join-Path $stageDir "LICENSE.txt")

Write-Host "[3/4] create zip..."
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path $stageDir -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host "[4/4] sha256..."
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash
"$hash *$(Split-Path -Leaf $zipPath)" | Set-Content -Path $hashPath -Encoding ascii

$sizeMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
Write-Host ""
Write-Host "ZIP : $zipPath"
Write-Host "SIZE: $sizeMb MB"
Write-Host "SHA : $hash"
Write-Host ""
Write-Host "Entries:"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    foreach ($entry in $archive.Entries) {
        $entryMb = [math]::Round($entry.Length / 1MB, 2)
        Write-Host ("  {0,8} MB  {1}" -f $entryMb, $entry.FullName)
    }
}
finally {
    $archive.Dispose()
}
