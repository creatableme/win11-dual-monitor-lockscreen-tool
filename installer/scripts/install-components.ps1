param(
    [Parameter(Mandatory = $true)][string]$PayloadRoot,
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string]$LogPath,
    [string]$StatePath = (Join-Path $env:ProgramData 'DualLockScreen\install-state.json')
)

$ErrorActionPreference = 'Stop'

$reportDir = Split-Path -Parent $LogPath
New-Item -ItemType Directory -Force -Path $reportDir | Out-Null
$reportPath = Join-Path $reportDir 'install-report.json'
$textReportPath = Join-Path $reportDir 'install-report.txt'
$runId = (Get-Date).ToString('yyyyMMdd-HHmmss')
$backupRoot = Join-Path $reportDir "backup\$runId"

function Write-Log([string]$message) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $message"
    Add-Content -Path $LogPath -Value $line -Encoding UTF8
    Write-Host $line
}

function Fail([string]$message) {
    Write-Log "ERROR: $message"
    throw $message
}

function Get-Sha256([string]$path) {
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-NormalizedPath([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return '' }
    return [IO.Path]::GetFullPath($path).TrimEnd('\').ToLowerInvariant()
}

function Get-ServiceImagePath([string]$pathName) {
    if ([string]::IsNullOrWhiteSpace($pathName)) { return '' }
    if ($pathName -match '^\s*"([^"]+)"') { return $matches[1] }
    return ($pathName -split '\s+')[0]
}

$errors = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]
$microReuse = $false
$voidReuse = $false
$runtimeInstalled = $false
$runtimeVersion = ''
$payloadFileCount = 0
$payloadChecked = 0

$microDir = Join-Path $env:ProgramFiles 'LockScreenWallpaper'
$microExe = Join-Path $microDir 'LockScreenWallpaper.exe'
# 托盘集成版本；低于此版本的旧包必须替换，不能仅凭“签名有效 + net10”复用。
$microRequiredVersion = [version]'1.0.1.995'

$voidDir = Join-Path $env:ProgramFiles 'VoidVolker\LockScreen'
$voidExe = Join-Path $voidDir 'LockScreen.exe'
$voidWallpaperExe = Join-Path $voidDir 'Wallpaper.exe'
$voidServiceExe = Join-Path $voidDir 'LogonService\LogonService.exe'
$voidConfig = Join-Path $env:ProgramData 'VoidVolker\LockScreen\settings.json'
$voidServiceName = 'LogonService'
$voidRequiredVersion = [version]'1.0.1.993'

$state = [ordered]@{
    schemaVersion = 2
    runId = $runId
    timestamp = (Get-Date).ToString('o')
    appDir = $AppDir
    status = 'in-progress'
    certificates = @()
    services = @()
    components = [ordered]@{}
    user = $null
    runtime = $null
}
$stateLoadedFromDisk = $false
if (Test-Path $StatePath) {
    try {
        $previous = Get-Content -Path $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $stateLoadedFromDisk = $true
        Write-Log "Loaded previous install state from $StatePath."
    }
    catch {
        Write-Log "Previous install state is unreadable and will be replaced: $($_.Exception.Message)"
    }
}

# 继承上一次安装记录的所有权：新一次安装不再把旧证书/服务算作“本次新增”，
# 但卸载仍需要知道它们是否由本产品创建。
if ($stateLoadedFromDisk) {
    foreach ($c in @($previous.certificates)) {
        if ($c -and $c.thumbprint) {
            $state.certificates = @($state.certificates) + [ordered]@{
                thumbprint = $c.thumbprint
                subject = $c.subject
                stores = @($c.stores)
                created = $false
                owned = [bool]($c.owned -or $c.created)
                keep = [bool]$c.keep
                recordedAt = $c.recordedAt
            }
        }
    }
    foreach ($s in @($previous.services)) {
        if ($s -and $s.name) {
            $state.services = @($state.services) + [ordered]@{
                name = $s.name
                imagePath = $s.imagePath
                created = $false
                owned = [bool]($s.owned -or $s.created)
                recordedAt = $s.recordedAt
            }
        }
    }
}

function Save-State {
    $dir = Split-Path -Parent $StatePath
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    ($state | ConvertTo-Json -Depth 10) | Set-Content -Path $StatePath -Encoding UTF8
}

function Find-PreviousCert([string]$thumbprint) {
    if (-not $stateLoadedFromDisk) { return $null }
    foreach ($c in @($previous.certificates)) {
        if ($c -and $c.thumbprint -eq $thumbprint) { return $c }
    }
    return $null
}

function Find-PreviousService([string]$name) {
    if (-not $stateLoadedFromDisk) { return $null }
    foreach ($s in @($previous.services)) {
        if ($s -and $s.name -eq $name) { return $s }
    }
    return $null
}

function Add-CertificateRecord([string]$thumbprint, [string]$subject, [string[]]$stores, [bool]$created, [bool]$owned, [bool]$keep) {
    $record = [ordered]@{
        thumbprint = $thumbprint
        subject = $subject
        stores = @($stores)
        created = $created
        owned = $owned
        keep = $keep
        recordedAt = (Get-Date).ToString('o')
    }
    $state.certificates = @(@($state.certificates) | Where-Object { $_ -and $_.thumbprint -ne $thumbprint }) + $record
    Save-State
}

function Add-ServiceRecord([string]$name, [string]$imagePath, [bool]$created, [bool]$owned) {
    $record = [ordered]@{
        name = $name
        imagePath = $imagePath
        created = $created
        owned = $owned
        keep = $keep
        recordedAt = (Get-Date).ToString('o')
    }
    $state.services = @($state.services) + $record
    Save-State
}

function Stop-ProcessByPath([string]$exePath) {
    $full = Get-NormalizedPath $exePath
    $stopped = @()
    foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue)) {
        if ([string]::IsNullOrWhiteSpace($p.ExecutablePath)) { continue }
        if ((Get-NormalizedPath $p.ExecutablePath) -ne $full) { continue }
        Write-Log "Stopping process $($p.Name) pid=$($p.ProcessId) path=$($p.ExecutablePath) (matched by full path)."
        try {
            Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop
        }
        catch {
            # uiAccess 进程可能拒绝普通结束请求；按已验证的 PID 调用 taskkill。
            & cmd.exe /c "taskkill /F /PID $($p.ProcessId) >nul 2>nul"
        }
        $stopped += $p.ProcessId
    }
    if ($stopped.Count -eq 0) {
        Write-Log "No running process matched full path $exePath."
    }
    return $stopped
}

function Backup-Component([string]$dir, [string]$name) {
    if (-not (Test-Path $dir)) { return '' }
    $dest = Join-Path $backupRoot $name
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $dir '*') -Destination $dest -Recurse -Force
    Write-Log "Backed up $dir to $dest"
    return $dest
}

function Restore-Component([string]$dir, [string]$backup, [string]$name) {
    if (-not $backup -or -not (Test-Path $backup)) { return }
    Write-Log "Restoring $name from $backup"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Copy-Item -Path (Join-Path $backup '*') -Destination $dir -Recurse -Force
}

function Test-PayloadManifest {
    $manifestPath = Join-Path $PayloadRoot 'checksums.sha256'
    if (-not (Test-Path $manifestPath)) {
        Fail "Payload checksum manifest is missing: $manifestPath"
    }

    $lines = Get-Content -Path $manifestPath -Encoding UTF8
    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        if ($trimmed.StartsWith('#')) { continue }
        $parts = $trimmed -split '\s+\*?', 2
        if ($parts.Count -ne 2) {
            Fail "Malformed checksum line: $trimmed"
        }
        $expected = $parts[0].ToLowerInvariant()
        $relative = $parts[1].Trim()
        $full = Join-Path $PayloadRoot $relative
        if (-not (Test-Path $full)) {
            Fail "Payload file is missing: $relative"
        }
        $actual = Get-Sha256 $full
        if ($actual -ne $expected) {
            Fail "Payload checksum mismatch for ${relative}: expected $expected, actual $actual"
        }
        $script:payloadChecked++
    }

    $actualFiles = @(Get-ChildItem -Path $PayloadRoot -Recurse -File |
        Where-Object { $_.Name -ne 'checksums.sha256' })
    $script:payloadFileCount = $actualFiles.Count
    if ($payloadChecked -ne $payloadFileCount) {
        Fail "Payload manifest covers $payloadChecked files but $payloadFileCount files were staged."
    }
    Write-Log "Payload verified: $payloadChecked files matched checksums.sha256."
}

function Get-ManifestHash([string]$relative) {
    $manifestPath = Join-Path $PayloadRoot 'checksums.sha256'
    foreach ($line in Get-Content -Path $manifestPath -Encoding UTF8) {
        if ($line -match '^([0-9a-fA-F]{64})\s+\*?(.+)$') {
            if ($matches[2].Trim() -ieq $relative) { return $matches[1].ToLowerInvariant() }
        }
    }
    return ''
}

try {
    Write-Log "Install started. runId=$runId PayloadRoot=$PayloadRoot AppDir=$AppDir"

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

    Test-PayloadManifest

    # ---------------- .NET 10 Desktop Runtime ----------------
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    $hasDesktop10 = $false
    if (Test-Path $dotnet) {
        $runtimes = & $dotnet --list-runtimes 2>$null
        $desktop10 = @($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 10\.' })
        if ($desktop10.Count -gt 0) {
            $hasDesktop10 = $true
            $runtimeVersion = ($desktop10[-1] -split '\s+')[1]
        }
    }

    if (-not $hasDesktop10) {
        $runtimeInstaller = Get-ChildItem -Path (Join-Path $PayloadRoot 'runtime') -Filter 'windowsdesktop-runtime-10.*-win-x64.exe' |
            Select-Object -First 1
        if (-not $runtimeInstaller) {
            Fail '.NET 10 Desktop Runtime installer is missing from the payload.'
        }
        Write-Log "Installing .NET 10 Desktop Runtime from $($runtimeInstaller.Name)..."
        $p = Start-Process -FilePath $runtimeInstaller.FullName -ArgumentList '/install', '/quiet', '/norestart' -Wait -PassThru
        $runtimeInstalled = $true
        Write-Log "Runtime installer exit code: $($p.ExitCode)"
        if ($p.ExitCode -notin @(0, 3010)) {
            Fail "Runtime installer failed with exit code $($p.ExitCode)."
        }
        $runtimes = & $dotnet --list-runtimes 2>$null
        $desktop10 = @($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 10\.' })
        if ($desktop10.Count -eq 0) {
            Fail 'Microsoft.WindowsDesktop.App 10.x is still missing after runtime installation.'
        }
        $hasDesktop10 = $true
        $runtimeVersion = ($desktop10[-1] -split '\s+')[1]
    }
    else {
        Write-Log "Microsoft.WindowsDesktop.App $runtimeVersion is already installed; reusing it."
    }
    $state.runtime = [ordered]@{
        desktop10 = $hasDesktop10
        version = $runtimeVersion
        installedNow = $runtimeInstalled
    }
    Save-State

    # ---------------- Microzello ----------------
    $microPreexisting = Test-Path $microExe
    $expectedMicroSha = Get-ManifestHash 'microzello\LockScreenWallpaper.exe'
    $microSigStatus = if (Test-Path $microExe) { (Get-AuthenticodeSignature $microExe).Status.ToString() } else { 'Missing' }
    $microHash = if (Test-Path $microExe) { Get-Sha256 $microExe } else { '' }
    $microVersion = if (Test-Path $microExe) {
        try { [version](Get-Item $microExe).VersionInfo.FileVersion } catch { $null }
    } else { $null }
    $microVersionOk = $microVersion -and ($microVersion -ge $microRequiredVersion)
    # 签名会改变 exe 哈希，不能直接和载荷哈希比较；以“签名有效 + net10.0 + 版本”
    # 判定兼容。版本判断保证装有旧托盘的机器会被升级，而不是被当成可复用。
    $microRuntimeConfig = Join-Path $microDir 'LockScreenWallpaper.runtimeconfig.json'
    $microRuntimeOk = (Test-Path $microRuntimeConfig) -and ((Get-Content $microRuntimeConfig -Raw) -match '"tfm":\s*"net10\.0"')
    if ((Test-Path $microExe) -and $microSigStatus -eq 'Valid' -and $microRuntimeOk -and $microVersionOk) {
        $microReuse = $true
        Write-Log "Reusing existing Microzello at $microExe (signature valid, net10.0, version $microVersion)."
    }
    else {
        if (Test-Path $microExe) {
            Write-Log "Existing Microzello needs replacement (version=$microVersion required=$microRequiredVersion hash=$microHash signature=$microSigStatus net10=$microRuntimeOk)."
        }

        Stop-ProcessByPath $microExe | Out-Null
        $microBackup = Backup-Component $microDir 'microzello'
        New-Item -ItemType Directory -Force -Path $microDir | Out-Null
        Copy-Item -Path (Join-Path $PayloadRoot 'microzello\*') -Destination $microDir -Force
        Write-Log 'Microzello payload copied to Program Files.'

        $subject = 'CN=LockScreenWallpaper Local Dev'
        $cert = Get-ChildItem Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
            Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey } |
            Select-Object -First 1
        $certCreated = $false
        $certOwned = $false
        if (-not $cert) {
            Write-Log 'Creating a machine-local code-signing certificate...'
            $cert = New-SelfSignedCertificate `
                -Type CodeSigningCert `
                -Subject $subject `
                -CertStoreLocation Cert:\LocalMachine\My `
                -KeyUsage DigitalSignature `
                -KeyExportPolicy NonExportable `
                -NotAfter (Get-Date).AddYears(5)
            $certCreated = $true
            $certOwned = $true
        }
        else {
            $previousCert = Find-PreviousCert $cert.Thumbprint
            if ($previousCert -and ($previousCert.owned -or $previousCert.created)) { $certOwned = $true }
        }

        $cerPath = Join-Path $env:TEMP "LockScreenWallpaper-$runId.cer"
        Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
        $addedStores = @()
        $previousCertForStores = Find-PreviousCert $cert.Thumbprint
        if ($previousCertForStores -and $previousCertForStores.stores) {
            $addedStores += @($previousCertForStores.stores)
        }
        foreach ($store in @('Cert:\LocalMachine\Root', 'Cert:\LocalMachine\TrustedPublisher')) {
            $already = Get-ChildItem $store | Where-Object { $_.Thumbprint -eq $cert.Thumbprint } | Select-Object -First 1
            if (-not $already) {
                Import-Certificate -FilePath $cerPath -CertStoreLocation $store | Out-Null
                $addedStores += ($store -replace 'Cert:\\LocalMachine\\', '')
                Write-Log "Imported certificate $($cert.Thumbprint) into $store."
            }
        }
        $certKeep = $microPreexisting
        if ($previousCertForStores -and $previousCertForStores.keep) { $certKeep = $true }
        Add-CertificateRecord $cert.Thumbprint $cert.Subject $addedStores $certCreated $certOwned $certKeep

        Write-Log "Signing $microExe..."
        Set-AuthenticodeSignature -FilePath $microExe -Certificate $cert -HashAlgorithm SHA256 | Out-Null
        $sig = Get-AuthenticodeSignature -FilePath $microExe
        if ($sig.Status -ne 'Valid') {
            Fail "Microzello signature check failed after signing: $($sig.Status) $($sig.StatusMessage)"
        }
        Write-Log 'Microzello installed and signature verified.'

        $state.components.microzello = [ordered]@{
            installed = $true
            reused = $false
            dir = $microDir
            preexisting = $microPreexisting
            backup = $microBackup
            files = @(Get-ChildItem -Path $microDir -Recurse -File | ForEach-Object { $_.FullName })
            signature = 'Valid'
            hash = (Get-Sha256 $microExe)
        }
        Save-State
    }

    if ($microReuse) {
        $state.components.microzello = [ordered]@{
            installed = $false
            reused = $true
            dir = $microDir
            preexisting = $microPreexisting
            backup = ''
            files = @()
            signature = $microSigStatus
            hash = $microHash
        }
        Save-State
    }

    # ---------------- VoidVolker ----------------
    $voidPreexisting = Test-Path $voidDir
    $voidService = Get-CimInstance Win32_Service -Filter "Name='$voidServiceName'" -ErrorAction SilentlyContinue
    $expectedServicePath = $voidServiceExe
    if ($voidService) {
        $actualServicePath = Get-ServiceImagePath $voidService.PathName
        if ((Get-NormalizedPath $actualServicePath) -ne (Get-NormalizedPath $expectedServicePath)) {
            Fail "Existing service '$voidServiceName' points to '$actualServicePath', not '$expectedServicePath'. Refusing to modify a service owned by another program."
        }
    }

    $voidCore = @(
        @{ Relative = 'voidvolker\LockScreen.exe'; Path = $voidExe },
        @{ Relative = 'voidvolker\Wallpaper.exe'; Path = $voidWallpaperExe },
        @{ Relative = 'voidvolker\Lib.dll'; Path = (Join-Path $voidDir 'Lib.dll') },
        @{ Relative = 'voidvolker\LogonService\LogonService.exe'; Path = $voidServiceExe }
    )
    $voidHashMatch = $true
    foreach ($item in $voidCore) {
        $expected = Get-ManifestHash $item.Relative
        if (-not (Test-Path $item.Path)) { $voidHashMatch = $false; break }
        if ((Get-Sha256 $item.Path) -ne $expected) { $voidHashMatch = $false; break }
    }

    if ($voidService -and $voidHashMatch -and $voidService.State -eq 'Running') {
        $voidReuse = $true
        Write-Log "Reusing existing VoidVolker and $voidServiceName (payload hashes match, service running)."
    }
    else {
        if ($voidService) {
            Write-Log "Stopping $voidServiceName (image path verified: $expectedServicePath)."
            Stop-Service -Name $voidServiceName -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 500
        }

        $voidVersion = if (Test-Path $voidExe) { [string](Get-Item $voidExe).VersionInfo.FileVersion } else { '' }
        Write-Log "Current VoidVolker version: $voidVersion (hashMatch=$voidHashMatch)."

        Stop-ProcessByPath $voidExe | Out-Null
        Stop-ProcessByPath $voidWallpaperExe | Out-Null
        $voidBackup = Backup-Component $voidDir 'voidvolker'
        New-Item -ItemType Directory -Force -Path $voidDir | Out-Null
        Copy-Item -Path (Join-Path $PayloadRoot 'voidvolker\*') -Destination $voidDir -Recurse -Force
        Write-Log 'VoidVolker payload copied to Program Files.'

        $serviceCreated = $false
        $serviceOwned = $false
        if (-not $voidService) {
            Write-Log 'Registering LogonService...'
            & $voidServiceExe /install 2>&1 | ForEach-Object { Write-Log $_ }
            $serviceCreated = $true
            $serviceOwned = $true
        }
        else {
            $previousService = Find-PreviousService $voidServiceName
            if ($previousService -and ($previousService.owned -or $previousService.created)) { $serviceOwned = $true }
        }

        $voidService = Get-Service -Name $voidServiceName -ErrorAction SilentlyContinue
        if (-not $voidService) {
            Fail 'LogonService is missing after VoidVolker installation.'
        }
        Add-ServiceRecord $voidServiceName $expectedServicePath $serviceCreated $serviceOwned
        Set-Service -Name $voidServiceName -StartupType Automatic
        if ($voidService.Status -ne 'Running') {
            Start-Service -Name $voidServiceName
            Start-Sleep -Seconds 1
            $voidService.Refresh()
        }
        if ($voidService.Status -ne 'Running') {
            Fail "LogonService did not start (status $($voidService.Status))."
        }
        Write-Log 'VoidVolker installed and LogonService started.'

        $state.components.voidvolker = [ordered]@{
            installed = $true
            reused = $false
            dir = $voidDir
            preexisting = $voidPreexisting
            backup = $voidBackup
            files = @(Get-ChildItem -Path $voidDir -Recurse -File | ForEach-Object { $_.FullName })
            service = $voidServiceName
            serviceImagePath = $expectedServicePath
        }
        Save-State
    }

    if ($voidReuse) {
        $state.components.voidvolker = [ordered]@{
            installed = $false
            reused = $true
            dir = $voidDir
            preexisting = $voidPreexisting
            backup = ''
            files = @()
            service = $voidServiceName
            serviceImagePath = $expectedServicePath
        }
        Save-State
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

    # ---------------- 当前登录用户：配置 / 自启动项 / 托盘进程 ----------------
    $explorer = Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } |
        Select-Object -First 1
    if (-not $explorer) {
        $explorer = Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" -ErrorAction SilentlyContinue |
            Select-Object -First 1
    }
    if (-not $explorer) {
        Fail 'Cannot determine the interactive desktop user (explorer.exe not found).'
    }
    $owner = Invoke-CimMethod -InputObject $explorer -MethodName GetOwner
    $interactiveAccount = "$($owner.Domain)\$($owner.User)"
    $interactiveSid = try {
        (New-Object Security.Principal.NTAccount($interactiveAccount)).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    catch {
        ''
    }
    if ([string]::IsNullOrWhiteSpace($interactiveSid)) {
        Fail "Cannot resolve the interactive user SID for $interactiveAccount."
    }
    Write-Log "Interactive user: $interactiveAccount ($interactiveSid)."

    $userResultPath = Join-Path $reportDir 'user-state.json'
    if (Test-Path $userResultPath) { Remove-Item $userResultPath -Force }

    $helper = Join-Path $AppDir 'DualLockScreen.exe'
    if (-not (Test-Path $helper)) {
        Fail "Main application is missing: $helper"
    }

    # 托盘组件通过这个指针找到主界面，不把安装路径写死在组件里。
    $installKey = 'HKLM:\SOFTWARE\DualLockScreen'
    $keyExisted = Test-Path $installKey
    New-Item -Path $installKey -Force | Out-Null
    Set-ItemProperty -Path $installKey -Name 'GuiPath' -Value $helper -Force
    Set-ItemProperty -Path $installKey -Name 'InstallPath' -Value $AppDir -Force
    $state.registry = [ordered]@{
        key = $installKey
        created = (-not $keyExisted)
        values = [ordered]@{
            GuiPath = $helper
            InstallPath = $AppDir
        }
    }
    Save-State
    Write-Log "Recorded GUI pointer in $installKey (created=$(-not $keyExisted))."

    $vbsPath = Join-Path $env:TEMP "duallock-user-setup-$runId.vbs"
    $vbs = @"
Set sh = CreateObject("WScript.Shell")
sh.Run """$helper"" --user-setup ""$userResultPath"" --micro-exe ""$microExe""", 0, False
"@
    [IO.File]::WriteAllText($vbsPath, $vbs, [System.Text.Encoding]::ASCII)

    Write-Log 'Starting per-user setup as the interactive user (config, Run key, tray process)...'
    Start-Process -FilePath explorer.exe -ArgumentList ('"' + $vbsPath + '"') | Out-Null

    $userState = $null
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 500
        if (Test-Path $userResultPath) {
            try {
                $userState = Get-Content -Path $userResultPath -Raw -Encoding UTF8 | ConvertFrom-Json
                break
            }
            catch {
                # 文件可能正写到一半，继续等。
            }
        }
    }
    Remove-Item $vbsPath -Force -ErrorAction SilentlyContinue
    if (-not $userState) {
        Fail 'Per-user setup did not produce a result file in 20 seconds.'
    }

    $userErrors = @($userState.errors)
    if ($userErrors.Count -gt 0) {
        Fail "Per-user setup failed: $($userErrors -join '; ')"
    }
    if ($userState.userSid -ne $interactiveSid) {
        Fail "Per-user setup ran as $($userState.userSid), expected $interactiveSid."
    }
    if (-not $userState.configPresent) {
        Fail "Microzello config was not created for the interactive user: $($userState.configPath)"
    }
    if ((Get-NormalizedPath ($userState.runKeyValue.Trim('"'))) -ne (Get-NormalizedPath $microExe)) {
        Fail "Run key value '$($userState.runKeyValue)' does not point to $microExe."
    }
    if ((Get-NormalizedPath $userState.processPath) -ne (Get-NormalizedPath $microExe)) {
        Fail "Microzello tray process path '$($userState.processPath)' does not match $microExe."
    }
    $processOwner = $null
    $trayProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$($userState.processId)" -ErrorAction SilentlyContinue
    if (-not $trayProcess) {
        Fail "Microzello tray process $($userState.processId) is no longer running."
    }
    $processOwner = Invoke-CimMethod -InputObject $trayProcess -MethodName GetOwner
    $processSid = try {
        (New-Object Security.Principal.NTAccount("$($processOwner.Domain)\$($processOwner.User)")).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    catch { '' }
    if ($processSid -ne $interactiveSid) {
        Fail "Microzello tray process owner is $processSid, expected $interactiveSid."
    }

    $state.user = [ordered]@{
        sid = $interactiveSid
        account = $interactiveAccount
        profilePath = $userState.profilePath
        configPath = $userState.configPath
        configCreated = $userState.configCreated
        runKeyName = $userState.runKeyName
        runKeyValue = $userState.runKeyValue
        processId = $userState.processId
        processPath = $userState.processPath
        verified = $true
    }
    Save-State
    Write-Log "Per-user state verified: config=$($userState.configPath) runKey=$($userState.runKeyName) process=$($userState.processId) owner=$interactiveAccount."

    # ---------------- Readiness ----------------
    Start-Sleep -Seconds 1
    $microRunning = [bool](Get-Process -Id $userState.processId -ErrorAction SilentlyContinue)
    $microSigStatus = if (Test-Path $microExe) { (Get-AuthenticodeSignature $microExe).Status.ToString() } else { 'Missing' }
    $microHashNow = if (Test-Path $microExe) { Get-Sha256 $microExe } else { '' }
    $microVersionNow = if (Test-Path $microExe) {
        try { [version](Get-Item $microExe).VersionInfo.FileVersion } catch { $null }
    } else { $null }
    $voidService = Get-CimInstance Win32_Service -Filter "Name='$voidServiceName'" -ErrorAction SilentlyContinue
    $voidVersion = if (Test-Path $voidExe) { (Get-Item $voidExe).VersionInfo.FileVersion } else { $null }
    $voidImage = if ($voidService) { Get-ServiceImagePath $voidService.PathName } else { '' }
    $microConfigPresent = Test-Path $userState.configPath

    if (-not (Test-Path $microExe)) { $errors.Add('Microzello executable is missing.') }
    if ($microSigStatus -ne 'Valid') { $errors.Add("Microzello signature is $microSigStatus.") }
    if (-not $microVersionNow) { $errors.Add('Microzello version is missing.') }
    elseif ($microVersionNow -lt $microRequiredVersion) { $errors.Add("Microzello version $microVersionNow is older than $microRequiredVersion (tray integration missing).") }
    if (-not $microConfigPresent) { $errors.Add('Microzello config is missing for the interactive user.') }
    if (-not $microRunning) { $errors.Add('Microzello tray process is not running.') }
    if (-not $voidService) { $errors.Add('LogonService is missing.') }
    elseif ($voidService.State -ne 'Running') { $errors.Add("LogonService state is $($voidService.State).") }
    elseif ((Get-NormalizedPath $voidImage) -ne (Get-NormalizedPath $voidServiceExe)) {
        $errors.Add("LogonService points to $voidImage instead of $voidServiceExe.")
    }
    if (-not $voidVersion) { $errors.Add('VoidVolker LockScreen.exe is missing.') }
    elseif ([version]$voidVersion -lt $voidRequiredVersion) { $errors.Add("VoidVolker version $voidVersion is older than $voidRequiredVersion.") }
    if (-not (Test-Path $voidConfig)) { $errors.Add('VoidVolker config is missing.') }
    if (-not (Test-Path (Join-Path $AppDir 'DualLockScreen.exe'))) { $errors.Add('DualLockScreen.exe is missing.') }

    $report = [ordered]@{
        timestamp = (Get-Date).ToString('o')
        runId = $runId
        windows = "$($os.Major).$($os.Minor) build $($os.Build)"
        payload = @{
            manifest = 'checksums.sha256'
            filesStaged = $payloadFileCount
            filesVerified = $payloadChecked
        }
        runtime = @{
            desktop10 = $hasDesktop10
            version = $runtimeVersion
            installedNow = $runtimeInstalled
        }
        microzello = @{
            reused = $microReuse
            path = $microExe
            version = if (Test-Path $microExe) { (Get-Item $microExe).VersionInfo.FileVersion } else { $null }
            requiredVersion = $microRequiredVersion.ToString()
            hash = $microHashNow
            signature = $microSigStatus
            running = $microRunning
            config = $userState.configPath
            configPresent = $microConfigPresent
            configCreated = $userState.configCreated
        }
        voidvolker = @{
            reused = $voidReuse
            path = $voidExe
            version = $voidVersion
            service = if ($voidService) { $voidService.State } else { 'Missing' }
            serviceImagePath = $voidImage
            startMode = if ($voidService) { $voidService.StartMode } else { 'Missing' }
            config = $voidConfig
            configPresent = (Test-Path $voidConfig)
        }
        user = $state.user
        app = @{
            dir = $AppDir
            exe = (Join-Path $AppDir 'DualLockScreen.exe')
        }
        statePath = $StatePath
        registry = $state.registry
        errors = @($errors)
        warnings = @($warnings)
    }

    ($report | ConvertTo-Json -Depth 8) | Set-Content -Path $reportPath -Encoding UTF8

    $lines = @(
        'DualLockScreen offline installer report',
        "Time: $($report.timestamp)",
        "Windows: $($report.windows)",
        "Payload: $payloadChecked/$payloadFileCount files verified against checksums.sha256",
        ".NET 10 Desktop Runtime: $runtimeVersion (installedNow=$runtimeInstalled)",
        "Microzello: reused=$microReuse version=$microVersionNow (required $microRequiredVersion) signature=$microSigStatus running=$microRunning config=$microConfigPresent",
        "VoidVolker: reused=$voidReuse version=$voidVersion service=$($report.voidvolker.service) image=$voidImage",
        "User: $interactiveAccount ($interactiveSid) config=$($userState.configPath) runKey=$($userState.runKeyName)",
        "State: $StatePath",
        "App: $(Join-Path $AppDir 'DualLockScreen.exe')",
        '',
        'Errors:'
    )
    if ($errors.Count -eq 0) { $lines += '  (none)' } else { foreach ($e in $errors) { $lines += "  - $e" } }
    $lines | Set-Content -Path $textReportPath -Encoding UTF8

    if ($errors.Count -gt 0) {
        Fail "Readiness failed: $($errors -join '; ')"
    }

    $state.status = 'installed'
    Save-State
    Write-Log 'Readiness OK. Components, runtime and per-user state verified.'
    exit 0
}
catch {
    $message = $_.Exception.Message
    Write-Log "FATAL: $message"
    $errors.Add($message)
    $state.status = 'failed'
    Save-State

    # 只回滚本次新装/替换的组件、新建的服务与证书；用户配置一律保留。
    try {
        if ($state.components.microzello -and $state.components.microzello.installed) {
            Stop-ProcessByPath $microExe | Out-Null
            Restore-Component $microDir $state.components.microzello.backup 'microzello'
        }
        if ($state.components.voidvolker -and $state.components.voidvolker.installed) {
            Stop-Service -Name $voidServiceName -Force -ErrorAction SilentlyContinue
            Stop-ProcessByPath $voidExe | Out-Null
            Stop-ProcessByPath $voidWallpaperExe | Out-Null
            Restore-Component $voidDir $state.components.voidvolker.backup 'voidvolker'
            $svc = Get-Service -Name $voidServiceName -ErrorAction SilentlyContinue
            if ($svc) { Start-Service -Name $voidServiceName -ErrorAction SilentlyContinue }
        }
        foreach ($s in @($state.services)) {
            if ($s -and $s.created) {
                $existing = Get-Service -Name $s.name -ErrorAction SilentlyContinue
                if ($existing) {
                    Stop-Service -Name $s.name -Force -ErrorAction SilentlyContinue
                    $cimService = Get-CimInstance Win32_Service -Filter "Name='$($s.name)'" -ErrorAction SilentlyContinue
                    if ($cimService) {
                        Invoke-CimMethod -InputObject $cimService -MethodName Delete | Out-Null
                    }
                    Write-Log "Rollback: removed service $($s.name)."
                }
            }
        }
        foreach ($c in @($state.certificates)) {
            if ($c -and $c.created) {
                foreach ($store in @($c.stores)) {
                    $storePath = "Cert:\LocalMachine\$store"
                    $found = Get-ChildItem $storePath -ErrorAction SilentlyContinue |
                        Where-Object { $_.Thumbprint -eq $c.thumbprint } | Select-Object -First 1
                    if ($found) {
                        Remove-Item -Path $found.PSPath -Force -ErrorAction SilentlyContinue
                        Write-Log "Rollback: removed certificate $($c.thumbprint) from $storePath."
                    }
                }
                $foundMy = Get-ChildItem Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
                    Where-Object { $_.Thumbprint -eq $c.thumbprint } | Select-Object -First 1
                if ($foundMy) {
                    Remove-Item -Path $foundMy.PSPath -Force -ErrorAction SilentlyContinue
                }
            }
        }
    }
    catch {
        Write-Log "Rollback warning: $($_.Exception.Message)"
    }

    $report = [ordered]@{
        timestamp = (Get-Date).ToString('o')
        runId = $runId
        status = 'failed'
        errors = @($errors)
        statePath = $StatePath
        microzello = @{ reused = $microReuse; path = $microExe }
        voidvolker = @{ reused = $voidReuse; path = $voidExe }
    }
    try {
        ($report | ConvertTo-Json -Depth 6) | Set-Content -Path $reportPath -Encoding UTF8
        @('DualLockScreen offline installer report', "FAILED: $message", '', 'See install.log for details.') |
            Set-Content -Path $textReportPath -Encoding UTF8
    }
    catch {
        # 报告写失败不能掩盖原始错误。
    }
    exit 1
}
