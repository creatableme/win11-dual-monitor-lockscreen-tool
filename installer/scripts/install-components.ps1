param(
    [Parameter(Mandatory = $true)][string]$PayloadRoot,
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$LogPath
)

$ErrorActionPreference = 'Stop'

$reportDir = Split-Path -Parent $LogPath
New-Item -ItemType Directory -Force -Path $reportDir | Out-Null
$reportPath = Join-Path $reportDir 'install-report.json'
$textReportPath = Join-Path $reportDir 'install-report.txt'

function Write-Log([string]$message) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $message"
    Add-Content -Path $LogPath -Value $line -Encoding UTF8
    Write-Host $line
}

function Fail([string]$message) {
    Write-Log "ERROR: $message"
    throw $message
}

$errors = New-Object System.Collections.Generic.List[string]
$microReuse = $false
$voidReuse = $false
$runtimeInstalled = $false

$microDir = Join-Path $env:ProgramFiles 'LockScreenWallpaper'
$microExe = Join-Path $microDir 'LockScreenWallpaper.exe'
$microConfig = Join-Path $env:APPDATA 'LockScreenWallpaper\settings.json'

$voidDir = Join-Path $env:ProgramFiles 'VoidVolker\LockScreen'
$voidExe = Join-Path $voidDir 'LockScreen.exe'
$voidServiceExe = Join-Path $voidDir 'LogonService\LogonService.exe'
$voidConfig = Join-Path $env:ProgramData 'VoidVolker\LockScreen\settings.json'
$voidRequiredVersion = [version]'1.0.1.993'

$runtimeInstaller = Join-Path $PayloadRoot 'runtime\windowsdesktop-runtime-9.0.23-win-x64.exe'

try {
    Write-Log "Install started. PayloadRoot=$PayloadRoot AppDir=$AppDir"

    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Fail 'Installer must run elevated.'
    }

    if (-not [Environment]::Is64BitOperatingSystem) {
        Fail 'Windows x64 is required.'
    }

    $os = [Environment]::OSVersion.Version
    if ($os.Build -lt 22000) {
        Fail "Windows 11 or later is required (build $($os.Build))."
    }

    foreach ($required in @(
        (Join-Path $PayloadRoot 'microzello\LockScreenWallpaper.exe'),
        (Join-Path $PayloadRoot 'voidvolker\LockScreen.exe'),
        (Join-Path $PayloadRoot 'voidvolker\LogonService\LogonService.exe'),
        $runtimeInstaller
    )) {
        if (-not (Test-Path $required)) {
            Fail "Payload missing: $required"
        }
    }

    # ---------------- .NET 9 Desktop Runtime ----------------
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    $hasDesktop9 = $false
    if (Test-Path $dotnet) {
        $runtimes = & $dotnet --list-runtimes 2>$null
        $hasDesktop9 = [bool]($runtimes -match 'Microsoft\.WindowsDesktop\.App 9\.')
    }

    if (-not $hasDesktop9) {
        Write-Log 'Installing .NET 9 Desktop Runtime (offline payload)...'
        $p = Start-Process -FilePath $runtimeInstaller -ArgumentList '/install', '/quiet', '/norestart' -Wait -PassThru
        $runtimeInstalled = $true
        Write-Log "Runtime installer exit code: $($p.ExitCode)"
        if ($p.ExitCode -notin @(0, 3010)) {
            Fail "Runtime installer failed with exit code $($p.ExitCode)."
        }

        $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
        if (-not (Test-Path $dotnet)) {
            Fail '.NET runtime was not found after installation.'
        }
        $runtimes = & $dotnet --list-runtimes 2>$null
        $hasDesktop9 = [bool]($runtimes -match 'Microsoft\.WindowsDesktop\.App 9\.')
        if (-not $hasDesktop9) {
            Fail 'Microsoft.WindowsDesktop.App 9.x is still missing after runtime installation.'
        }
    }
    else {
        Write-Log 'Microsoft.WindowsDesktop.App 9.x is already installed; reusing it.'
    }

    # ---------------- Microzello ----------------
    if (Test-Path $microExe) {
        $existingSig = Get-AuthenticodeSignature -FilePath $microExe
        if ($existingSig.Status -eq 'Valid') {
            $microReuse = $true
            Write-Log "Reusing existing Microzello install at $microExe (signature valid)."
        }
        else {
            Write-Log "Existing Microzello signature is $($existingSig.Status); reinstalling."
        }
    }

    if (-not $microReuse) {
        Write-Log 'Installing Microzello payload...'
        & cmd.exe /c "taskkill /F /IM LockScreenWallpaper.exe >nul 2>nul"
        Start-Sleep -Milliseconds 500
        New-Item -ItemType Directory -Force -Path $microDir | Out-Null
        Copy-Item -Path (Join-Path $PayloadRoot 'microzello\*') -Destination $microDir -Force

        $subject = 'CN=LockScreenWallpaper Local Dev'
        $cert = Get-ChildItem Cert:\LocalMachine\My |
            Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey } |
            Select-Object -First 1
        if (-not $cert) {
            Write-Log 'Creating a machine-local code-signing certificate...'
            $cert = New-SelfSignedCertificate `
                -Type CodeSigningCert `
                -Subject $subject `
                -CertStoreLocation Cert:\LocalMachine\My `
                -KeyUsage DigitalSignature `
                -KeyExportPolicy NonExportable `
                -NotAfter (Get-Date).AddYears(5)
        }

        $cerPath = Join-Path $env:TEMP 'LockScreenWallpaper.cer'
        Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
        foreach ($store in @('Cert:\LocalMachine\Root', 'Cert:\LocalMachine\TrustedPublisher')) {
            $already = Get-ChildItem $store | Where-Object { $_.Thumbprint -eq $cert.Thumbprint } | Select-Object -First 1
            if (-not $already) {
                Import-Certificate -FilePath $cerPath -CertStoreLocation $store | Out-Null
            }
        }

        Write-Log "Signing $microExe..."
        Set-AuthenticodeSignature -FilePath $microExe -Certificate $cert -HashAlgorithm SHA256 | Out-Null
        $sig = Get-AuthenticodeSignature -FilePath $microExe
        if ($sig.Status -ne 'Valid') {
            Fail "Microzello signature check failed after signing: $($sig.Status) $($sig.StatusMessage)"
        }
        Write-Log 'Microzello installed and signature verified.'
    }

    if (-not (Test-Path $microConfig)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $microConfig) | Out-Null
        $microJson = @"
{
  "DefaultImagePath": "",
  "PerMonitorImages": {},
  "RunAtStartup": true
}
"@
        [IO.File]::WriteAllText($microConfig, $microJson, (New-Object System.Text.UTF8Encoding($false)))
        Write-Log "Created default Microzello config at $microConfig."
    }
    else {
        Write-Log 'Preserving existing Microzello config.'
    }

    # Start Microzello as the interactive user (via Explorer, not elevated).
    if (-not (Get-Process LockScreenWallpaper -ErrorAction SilentlyContinue)) {
        Write-Log 'Starting Microzello tray app...'
        Start-Process -FilePath explorer.exe -ArgumentList ('"' + $microExe + '"') | Out-Null
        Start-Sleep -Seconds 3
    }
    else {
        Write-Log 'Microzello is already running.'
    }

    # ---------------- VoidVolker ----------------
    $voidVersion = $null
    if (Test-Path $voidExe) {
        $voidVersion = [version](Get-Item $voidExe).VersionInfo.FileVersion
    }
    $voidService = Get-Service -Name 'LogonService' -ErrorAction SilentlyContinue
    if ($voidVersion -and $voidVersion -ge $voidRequiredVersion -and $voidService) {
        $voidReuse = $true
        Write-Log "Reusing existing VoidVolker $voidVersion and LogonService."
    }

    if (-not $voidReuse) {
        Write-Log 'Installing VoidVolker payload...'
        if (Test-Path $voidServiceExe) {
            & $voidServiceExe /stop 2>$null | Out-Null
        }
        Stop-Service -Name 'LogonService' -Force -ErrorAction SilentlyContinue
        & cmd.exe /c "taskkill /F /IM LockScreen.exe /IM Wallpaper.exe >nul 2>nul"
        Start-Sleep -Milliseconds 500

        New-Item -ItemType Directory -Force -Path $voidDir | Out-Null
        Copy-Item -Path (Join-Path $PayloadRoot 'voidvolker\*') -Destination $voidDir -Recurse -Force

        if (Test-Path $voidServiceExe) {
            Write-Log 'Registering LogonService...'
            & $voidServiceExe /install 2>&1 | ForEach-Object { Write-Log $_ }
            & $voidServiceExe /start 2>&1 | ForEach-Object { Write-Log $_ }
            Start-Sleep -Seconds 1
        }

        $voidService = Get-Service -Name 'LogonService' -ErrorAction SilentlyContinue
        if (-not $voidService) {
            Fail 'LogonService is missing after VoidVolker installation.'
        }
        Set-Service -Name 'LogonService' -StartupType Automatic
        if ($voidService.Status -ne 'Running') {
            Start-Service -Name 'LogonService'
        }
        Write-Log 'VoidVolker installed and LogonService started.'
    }
    else {
        Set-Service -Name 'LogonService' -StartupType Automatic
        if ($voidService.Status -ne 'Running') {
            Start-Service -Name 'LogonService'
        }
    }

    if (-not (Test-Path $voidConfig)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $voidConfig) | Out-Null
        $voidJson = @"
{
  "wallpaper": "",
  "wallpaperMode": "one",
  "screens": []
}
"@
        [IO.File]::WriteAllText($voidConfig, $voidJson, (New-Object System.Text.UTF8Encoding($false)))
        Write-Log "Created default VoidVolker config at $voidConfig."
    }
    else {
        Write-Log 'Preserving existing VoidVolker config.'
    }

    # ---------------- Readiness ----------------
    Start-Sleep -Seconds 1
    $microRunning = [bool](Get-Process LockScreenWallpaper -ErrorAction SilentlyContinue)
    $microSigStatus = if (Test-Path $microExe) { (Get-AuthenticodeSignature $microExe).Status } else { 'Missing' }
    $voidService = Get-Service -Name 'LogonService' -ErrorAction SilentlyContinue
    $voidVersion = if (Test-Path $voidExe) { (Get-Item $voidExe).VersionInfo.FileVersion } else { $null }

    if (-not (Test-Path $microExe)) { $errors.Add('Microzello executable is missing.') }
    if ($microSigStatus -ne 'Valid') { $errors.Add("Microzello signature is $microSigStatus.") }
    if (-not (Test-Path $microConfig)) { $errors.Add('Microzello config is missing.') }
    if (-not $microRunning) { $errors.Add('Microzello tray process is not running.') }
    if (-not $voidService) { $errors.Add('LogonService is missing.') }
    elseif ($voidService.Status -ne 'Running') { $errors.Add("LogonService status is $($voidService.Status).") }
    if (-not $voidVersion) { $errors.Add('VoidVolker LockScreen.exe is missing.') }
    elseif ([version]$voidVersion -lt $voidRequiredVersion) { $errors.Add("VoidVolker version $voidVersion is older than $voidRequiredVersion.") }
    if (-not (Test-Path $voidConfig)) { $errors.Add('VoidVolker config is missing.') }
    if (-not (Test-Path (Join-Path $AppDir 'DualLockScreen.exe'))) { $errors.Add('DualLockScreen.exe is missing.') }

    $report = [ordered]@{
        timestamp = (Get-Date).ToString('o')
        windows = "$($os.Major).$($os.Minor) build $($os.Build)"
        runtime = @{
            desktop9 = $hasDesktop9
            installedNow = $runtimeInstalled
        }
        microzello = @{
            reused = $microReuse
            path = $microExe
            signature = $microSigStatus
            running = $microRunning
            config = $microConfig
            configPresent = (Test-Path $microConfig)
        }
        voidvolker = @{
            reused = $voidReuse
            path = $voidExe
            version = $voidVersion
            service = if ($voidService) { $voidService.Status.ToString() } else { 'Missing' }
            startMode = if ($voidService) { (Get-CimInstance Win32_Service -Filter "Name='LogonService'").StartMode } else { 'Missing' }
            config = $voidConfig
            configPresent = (Test-Path $voidConfig)
        }
        app = @{
            dir = $AppDir
            exe = (Join-Path $AppDir 'DualLockScreen.exe')
        }
        errors = @($errors)
    }

    ($report | ConvertTo-Json -Depth 6) | Set-Content -Path $reportPath -Encoding UTF8

    $lines = @(
        'DualLockScreen offline installer report',
        "Time: $($report.timestamp)",
        "Windows: $($report.windows)",
        ".NET 9 Desktop Runtime: installed=$($hasDesktop9) installedNow=$runtimeInstalled",
        "Microzello: reused=$microReuse signature=$microSigStatus running=$microRunning config=$(Test-Path $microConfig)",
        "VoidVolker: reused=$voidReuse version=$voidVersion service=$($report.voidvolker.service) config=$(Test-Path $voidConfig)",
        "App: $(Join-Path $AppDir 'DualLockScreen.exe')",
        '',
        'Errors:'
    )
    if ($errors.Count -eq 0) {
        $lines += '  (none)'
    }
    else {
        foreach ($e in $errors) { $lines += "  - $e" }
    }
    $lines | Set-Content -Path $textReportPath -Encoding UTF8

    if ($errors.Count -gt 0) {
        Write-Log "Readiness FAILED: $($errors -join '; ')"
        exit 1
    }

    Write-Log 'Readiness OK. All components are installed and running.'
    exit 0
}
catch {
    $message = $_.Exception.Message
    Write-Log "FATAL: $message"
    $errors.Add($message)
    $report = [ordered]@{
        timestamp = (Get-Date).ToString('o')
        errors = @($errors)
        microzello = @{ reused = $microReuse; path = $microExe; config = $microConfig }
        voidvolker = @{ reused = $voidReuse; path = $voidExe; config = $voidConfig }
    }
    try {
        ($report | ConvertTo-Json -Depth 6) | Set-Content -Path $reportPath -Encoding UTF8
        @('DualLockScreen offline installer report', "FAILED: $message", '', 'See install.log for details.') |
            Set-Content -Path $textReportPath -Encoding UTF8
    }
    catch {
        # Reporting failure must not mask the original error.
    }
    exit 1
}
