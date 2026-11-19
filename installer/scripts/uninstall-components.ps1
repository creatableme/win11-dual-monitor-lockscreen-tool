param(
    [Parameter(Mandatory = $true)][string]$StatePath,
    [Parameter(Mandatory = $true)][string]$LogPath
)

$ErrorActionPreference = 'Stop'

$logDir = Split-Path -Parent $LogPath
if (-not (Test-Path $logDir)) {
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
}

function Write-Log([string]$message) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $message"
    Add-Content -Path $LogPath -Value $line -Encoding UTF8
    Write-Host $line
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

function Test-Owned($item) {
    if ($null -eq $item) { return $false }
    return [bool]($item.owned -or $item.created)
}

function Remove-EmptyDirectories([string]$root, [string]$stopAt) {
    $rootFull = Get-NormalizedPath $root
    $stopFull = Get-NormalizedPath $stopAt
    if (-not $rootFull.StartsWith($stopFull)) { return }

    $dirs = @(Get-ChildItem -Path $root -Recurse -Directory -ErrorAction SilentlyContinue |
        Sort-Object { $_.FullName.Length } -Descending)
    foreach ($dir in $dirs) {
        $full = Get-NormalizedPath $dir.FullName
        if ($full -eq $stopFull) { continue }
        $remaining = @(Get-ChildItem -Path $dir.FullName -Force -ErrorAction SilentlyContinue)
        if ($remaining.Count -eq 0) {
            Remove-Item -Path $dir.FullName -Force -ErrorAction SilentlyContinue
            Write-Log "Removed empty directory $($dir.FullName)"
        }
    }
}

Write-Log "Uninstall cleanup started. StatePath=$StatePath"

if (-not (Test-Path $StatePath)) {
    Write-Log 'No install state was recorded; nothing extra to clean.'
    exit 0
}

try {
    $state = Get-Content -Path $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json
}
catch {
    Write-Log "Install state is unreadable; refusing to guess what to remove: $($_.Exception.Message)"
    exit 0
}

# ---------------- Services recorded as created by this product ----------------
foreach ($s in @($state.services)) {
    if (-not (Test-Owned $s)) { continue }
    $service = Get-CimInstance Win32_Service -Filter "Name='$($s.name)'" -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Log "Service $($s.name) is already absent."
        continue
    }
    $actual = Get-ServiceImagePath $service.PathName
    if ((Get-NormalizedPath $actual) -ne (Get-NormalizedPath $s.imagePath)) {
        Write-Log "Skipping service $($s.name): it now points to '$actual', not the recorded '$($s.imagePath)'."
        continue
    }
    Write-Log "Stopping and deleting service $($s.name) (image verified: $actual)."
    Stop-Service -Name $s.name -Force -ErrorAction SilentlyContinue
    Invoke-CimMethod -InputObject $service -MethodName Delete | Out-Null
}

# ---------------- Certificates recorded as created by this product ----------------
foreach ($c in @($state.certificates)) {
    if (-not (Test-Owned $c)) { continue }
    if ($c.keep) {
        Write-Log "Keeping certificate $($c.thumbprint): a pre-existing component still depends on it."
        continue
    }
    $stores = @($c.stores)
    if ($stores.Count -eq 0) { $stores = @('Root', 'TrustedPublisher') }
    foreach ($store in $stores) {
        if ([string]::IsNullOrWhiteSpace($store)) { continue }
        $storePath = "Cert:\LocalMachine\$store"
        $found = Get-ChildItem $storePath -ErrorAction SilentlyContinue |
            Where-Object { $_.Thumbprint -eq $c.thumbprint } | Select-Object -First 1
        if ($found) {
            Remove-Item -Path $found.PSPath -Force -ErrorAction SilentlyContinue
            Write-Log "Removed certificate $($c.thumbprint) from $storePath."
        }
    }
    $foundMy = Get-ChildItem Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
        Where-Object { $_.Thumbprint -eq $c.thumbprint } | Select-Object -First 1
    if ($foundMy) {
        Remove-Item -Path $foundMy.PSPath -Force -ErrorAction SilentlyContinue
        Write-Log "Removed certificate $($c.thumbprint) from LocalMachine\My."
    }
}

# ---------------- Component files recorded at install time ----------------
foreach ($name in @('microzello', 'voidvolker')) {
    $component = $state.components.$name
    if (-not $component -or -not $component.installed) { continue }
    if ($component.preexisting) {
        Write-Log "Keeping $name files: the component was already installed before this product."
        continue
    }
    $dir = [string]$component.dir
    if ([string]::IsNullOrWhiteSpace($dir)) { continue }
    $dirFull = Get-NormalizedPath $dir
    $removed = 0
    foreach ($file in @($component.files)) {
        if ([string]::IsNullOrWhiteSpace($file)) { continue }
        $fileFull = Get-NormalizedPath $file
        if (-not $fileFull.StartsWith($dirFull + '\')) {
            Write-Log "Skipping file outside component directory: $file"
            continue
        }
        if (Test-Path -LiteralPath $file) {
            Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
            $removed++
        }
    }
    Write-Log "Removed $removed recorded files from $dir."
    Remove-EmptyDirectories $dir $dir
}

# ---------------- Per-user Run value (only if still ours) ----------------
if ($state.user -and -not [string]::IsNullOrWhiteSpace($state.user.runKeyName)) {
    $sid = [string]$state.user.sid
    $runValue = [string]$state.user.runKeyValue
    $profilePath = [string]$state.user.profilePath
    if (-not [string]::IsNullOrWhiteSpace($sid)) {
        $hive = "Registry::HKEY_USERS\$sid"
        $loadedHere = $false
        if (-not (Test-Path $hive)) {
            $ntUser = Join-Path $profilePath 'NTUSER.DAT'
            if (Test-Path $ntUser) {
                & reg.exe load "HKU\$sid" "$ntUser" 2>&1 | ForEach-Object { Write-Log $_ }
                $loadedHere = $true
            }
        }

        try {
            $runKey = "$hive\Software\Microsoft\Windows\CurrentVersion\Run"
            if (Test-Path $runKey) {
                $current = (Get-ItemProperty -Path $runKey -Name $state.user.runKeyName -ErrorAction SilentlyContinue).$($state.user.runKeyName)
                if ($null -ne $current -and $current -eq $runValue) {
                    Remove-ItemProperty -Path $runKey -Name $state.user.runKeyName -Force -ErrorAction SilentlyContinue
                    Write-Log "Removed user startup value $($state.user.runKeyName) for $sid."
                }
                elseif ($null -ne $current) {
                    Write-Log "Keeping startup value $($state.user.runKeyName): it now points to '$current'."
                }
            }
        }
        finally {
            if ($loadedHere) {
                & reg.exe unload "HKU\$sid" 2>&1 | ForEach-Object { Write-Log $_ }
            }
        }
    }
}

# ---------------- GUI pointer registry key (only values we wrote) ----------------
if ($state.registry -and -not [string]::IsNullOrWhiteSpace($state.registry.key)) {
    $keyPath = [string]$state.registry.key
    if (Test-Path $keyPath) {
        foreach ($property in @($state.registry.values.PSObject.Properties)) {
            $expected = [string]$property.Value
            $current = (Get-ItemProperty -Path $keyPath -Name $property.Name -ErrorAction SilentlyContinue).$($property.Name)
            if ($null -ne $current -and $current -eq $expected) {
                Remove-ItemProperty -Path $keyPath -Name $property.Name -Force -ErrorAction SilentlyContinue
                Write-Log "Removed registry value $($property.Name) from $keyPath."
            }
        }

        if ($state.registry.created) {
            $remaining = @(Get-ChildItem -Path $keyPath -ErrorAction SilentlyContinue)
            if ($remaining.Count -eq 0) {
                Remove-Item -Path $keyPath -Force -ErrorAction SilentlyContinue
                Write-Log "Removed empty registry key $keyPath."
            }
        }
    }
}

# 用户配置（Microzello / VoidVolker settings.json）按设计保留，不在这里删除。
Remove-Item -Path $StatePath -Force -ErrorAction SilentlyContinue
Write-Log 'Uninstall cleanup finished. User configuration was preserved.'
exit 0
