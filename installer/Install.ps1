# Libris installer (same-name upgrade of Libris v0.1).
# Complete-package install only: extract the release zip, close Altium
# Designer, run Install.cmd, pick X2.exe. Never copy payload files by hand.
# Layout (host/README.md): the panel stays "Libris", registration stays
# System\Libris.ins, the runtime goes to System\Libris\0.2.0-pcb5\ and the
# frozen-ABI host/core DLLs sit in the System folder, as in v0.1. The old
# v0.1 runtime folder and the previous Libris.ins are kept as backups, so
# rolling back is restoring the backed-up .ins. User data in
# Documents\Libris and %LOCALAPPDATA%\Libris is never touched.
# Same-version reinstalls rename the previous 0.2.0-pcb5 runtime to a
# timestamped backup before deploying, and any failure rolls back to the
# pre-install state. Every failure prints a visible error, exits non-zero.
[CmdletBinding()]
param(
    [string]$AltiumExe,
    [switch]$NonInteractive,
    [switch]$SelfCheck,
    [switch]$DryRun,
    [switch]$RequireWebView2,
    # Internal: set when re-launched elevated; prevents elevation loops.
    [switch]$ElevatedChild,
    [string]$LogFile
)

$ErrorActionPreference = 'Stop'
$installerDir = $PSScriptRoot
. (Join-Path $installerDir 'Installer.Common.ps1')

$logPath = Initialize-LibrisLog -LogFile $LogFile -Prefix 'install'
$exitCode = 0
$backupRuntime = $null
$backupIns = $null
$backupLegacyIns = $null
$runtimeDir = $null
$insPath = $null
$legacyInsPath = $null
$hadIns = $false
$deployedRuntime = $false
$insWritten = $false
$legacyInsRemoved = $false
$systemDeployStarted = $false
$systemBackups = @()

try {
    $release = Get-LibrisRelease -InstallerDir $installerDir
    $version = [string]$release.Version
    $runtimeDirectory = [string]$release.RuntimeDirectory
    Write-LibrisLog "Libris $version installer starting. Log: $logPath"
    Write-LibrisLog 'Same-name upgrade: panel Libris, registration Libris.ins.'
    Write-LibrisLog 'Data paths are unchanged: Documents\Libris and %LOCALAPPDATA%\Libris.'

    $packageRoot = Get-PackageRoot -InstallerDir $installerDir
    $verified = Test-PackageManifest -PackageRoot $packageRoot
    Write-LibrisLog "Package verified: $verified files match MANIFEST.sha256."

    # Payload mirrors the runtime layout: payload\web\, payload\online\
    # deploy into System\Libris\0.2.0-pcb5\; payload\host\ holds the
    # frozen-ABI host/core DLLs for the System folder. Release.psd1 in
    # the runtime is supplied from installer\Release.psd1 at deploy time.
    $payloadDir = Join-Path $packageRoot 'payload'
    $placeholder = @(Get-ChildItem -LiteralPath $payloadDir -Recurse `
        -Filter 'PLACEHOLDER.txt' -File -ErrorAction SilentlyContinue)
    if ($placeholder.Count -gt 0) {
        throw 'This is a placeholder/sample package (no real host/converter build). It cannot be installed; use a release package built on Windows.'
    }
    $missing = Get-MissingRuntimeFiles -Root $payloadDir
    if ($missing.Count -gt 0) {
        $hint = ''
        if (Test-Path -LiteralPath (Join-Path $payloadDir 'web\dist\index.html')) {
            $hint = ' The package uses the old payload\web\dist layout; the web UI must be at payload\web\index.html.'
        }
        throw ("Package payload is incomplete; missing:`n - payload\" +
               ($missing -join "`n - payload\") +
               "`nThis zip is incomplete; re-download the release package." + $hint)
    }
    $hostDir = Join-Path $payloadDir 'host'
    $coreFiles = @()
    if (Test-Path -LiteralPath $hostDir) {
        $coreFiles = @(Get-ChildItem -LiteralPath $hostDir `
            -Filter ([string]$release.CoreDllPattern) -File | Sort-Object Name)
    }
    if ($coreFiles.Count -eq 0) {
        throw "Shared core missing from package: payload\host\$($release.CoreDllPattern). This zip is incomplete; re-download the release package."
    }
    # Without an AD target yet, this only proves a host DLL exists.
    # The pairing check proves the core that host loads by name is in
    # the package too (not just some core); it runs again below for
    # the host finally selected for the chosen AD version.
    $hostChoice = Select-LibrisHostDll -HostDir $hostDir `
        -Pattern ([string]$release.HostDllPattern)
    $pairedCore = Assert-HostCorePair -PackageRoot $packageRoot `
        -HostDir $hostDir -HostDllName $hostChoice.File.Name

    if ($SelfCheck) {
        Write-LibrisLog "Self-check passed for Libris $version ($verified files, runtime payload complete, host $($hostChoice.File.Name) -> core $pairedCore). No changes made."
        exit 0
    }

    $altium = Select-AltiumExe -AltiumExe $AltiumExe -NonInteractive:$NonInteractive
    Write-LibrisLog "Altium Designer: $altium"
    Assert-AltiumClosed -AltiumExe $altium
    Confirm-WebView2Runtime -NonInteractive:$NonInteractive -RequireWebView2:$RequireWebView2

    $systemDir = Join-Path (Split-Path -Parent $altium) 'System'
    if (-not (Test-Path -LiteralPath $systemDir)) {
        throw "Altium System folder not found: $systemDir. Check that the selected X2.exe is a full Altium Designer installation."
    }
    $runtimeRoot = Join-Path $systemDir ([string]$release.RuntimeRoot)
    $runtimeDir = Join-Path $runtimeRoot $runtimeDirectory
    $insPath = Join-Path $systemDir ([string]$release.InsFile)
    $hadIns = Test-Path -LiteralPath $insPath -PathType Leaf
    if ($hadIns) {
        $insContent = Get-Content -LiteralPath $insPath -Raw -Encoding UTF8
        if ($insContent -notmatch "EditorName\s*=\s*'Libris'") {
            throw "Existing $insPath belongs to another plugin (EditorName is not 'Libris'); refusing to overwrite it. Nothing was changed."
        }
    }
    # Registration left by an earlier parallel-name build: back it up and
    # remove it on success so Panels shows only the one Libris panel.
    # Its runtime folder is kept, like every other backup.
    $legacyInsPath = Join-Path $systemDir 'LibrisNext.ins'
    $hasLegacyIns = $false
    if (Test-Path -LiteralPath $legacyInsPath -PathType Leaf) {
        $legacyContent = Get-Content -LiteralPath $legacyInsPath -Raw -Encoding UTF8
        $hasLegacyIns = ($legacyContent -match "EditorName\s*=\s*'Libris Next'")
    }

    $adMajor = Get-AltiumMajorVersion -AltiumExe $altium
    $hostChoice = Select-LibrisHostDll -HostDir $hostDir `
        -Pattern ([string]$release.HostDllPattern) -AdMajor $adMajor
    $hostDllName = $hostChoice.File.Name
    $pairedCore = Assert-HostCorePair -PackageRoot $packageRoot `
        -HostDir $hostDir -HostDllName $hostDllName
    Write-LibrisLog "Host/core pairing verified: $hostDllName -> $pairedCore"
    if ($adMajor -gt 0) {
        Write-LibrisLog "Altium major version: AD$adMajor; host assembly: $hostDllName"
        if (-not $hostChoice.Exact) {
            Write-LibrisLog "Compatibility install: AD$adMajor uses the $hostDllName adapter; verify it in this AD version." 'WARN'
        }
    } else {
        Write-LibrisLog "Could not detect the AD major version; using host assembly $hostDllName." 'WARN'
    }
    $oldRuntimeDir = Join-Path $runtimeRoot '0.1.0-pcb5'
    $hasOldRuntime = Test-Path -LiteralPath $oldRuntimeDir

    if ($DryRun) {
        Write-LibrisLog "Dry run: would deploy the runtime payload to $runtimeDir (Release.psd1, web\, online\bin\easyeda2altium.exe, online\bin\webview2\)"
        Write-LibrisLog "Dry run: would deploy $hostDllName and $($coreFiles.Count) core DLL(s) to $systemDir"
        Write-LibrisLog "Dry run: would write $insPath (panel Libris, EditorExePath '$hostDllName')"
        if ($hadIns) {
            Write-LibrisLog 'Dry run: the previous Libris.ins would first be copied to a timestamped backup.'
        }
        if ($hasLegacyIns) {
            Write-LibrisLog 'Dry run: the parallel-name LibrisNext.ins would be backed up and removed.'
        }
        if (Test-Path -LiteralPath $runtimeDir) {
            Write-LibrisLog "Dry run: existing $runtimeDirectory runtime would first be renamed to a timestamped backup (same-version reinstall)."
        }
        if ($hasOldRuntime) {
            Write-LibrisLog "Dry run: the v0.1 runtime $oldRuntimeDir would be kept untouched for rollback."
        }
        Write-LibrisLog 'Dry run finished. No changes made.'
        exit 0
    }

    if (-not (Test-DirectoryWritable -Directory $systemDir)) {
        if ($ElevatedChild -or (Test-IsAdministrator)) {
            throw "Cannot write to $systemDir even with administrator rights. Check folder permissions/antivirus, then retry. Nothing was changed."
        }
        $childArgs = @('-ElevatedChild', '-NonInteractive', '-LogFile', ('"{0}"' -f $logPath),
                       '-AltiumExe', ('"{0}"' -f $altium))
        if ($RequireWebView2) { $childArgs += '-RequireWebView2' }
        $childExit = Invoke-ElevatedSelf -ScriptPath $PSCommandPath `
            -Arguments $childArgs -LogFile $logPath
        exit $childExit
    }

    # --- deploy, with backup + rollback ---------------------------------
    if (-not (Test-Path -LiteralPath $runtimeRoot)) {
        New-Item -ItemType Directory -Path $runtimeRoot -Force | Out-Null
    }
    if (Test-Path -LiteralPath $runtimeDir) {
        # Same-version reinstall (or retry after a partial install): move
        # the old runtime aside first; never overwrite it in place.
        $backupRuntime = Join-Path $runtimeRoot `
            (New-BackupName -BaseName $runtimeDirectory)
        Write-LibrisLog "Existing $runtimeDirectory runtime found; renaming it to backup: $backupRuntime"
        Move-Item -LiteralPath $runtimeDir -Destination $backupRuntime
    }
    if ($hadIns) {
        $backupIns = Join-Path $systemDir `
            (New-BackupName -BaseName ([string]$release.InsFile))
        Copy-Item -LiteralPath $insPath -Destination $backupIns
        Write-LibrisLog "Previous Libris.ins backed up to: $backupIns"
    }
    if ($hasLegacyIns) {
        $backupLegacyIns = Join-Path $systemDir `
            (New-BackupName -BaseName 'LibrisNext.ins')
        Copy-Item -LiteralPath $legacyInsPath -Destination $backupLegacyIns
        Write-LibrisLog "Parallel-name LibrisNext.ins backed up to: $backupLegacyIns"
    }

    $stagingDir = Join-Path $runtimeRoot ('.staging-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
    try {
        Get-ChildItem -LiteralPath $payloadDir |
            Where-Object { $_.Name -ne 'host' } |
            ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination $stagingDir `
                    -Recurse -Force
            }
        Copy-Item -LiteralPath (Join-Path $installerDir 'Release.psd1') `
            -Destination (Join-Path $stagingDir 'Release.psd1') -Force
        $missingDeployed = Get-MissingRuntimeFiles -Root $stagingDir `
            -IncludeReleaseFile
        if ($missingDeployed.Count -gt 0) {
            throw ("Deployed runtime would be incomplete; missing:`n - " +
                   ($missingDeployed -join "`n - "))
        }
        Move-Item -LiteralPath $stagingDir -Destination $runtimeDir
    } finally {
        if (Test-Path -LiteralPath $stagingDir) {
            Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    $deployedRuntime = $true

    # Host + core DLLs go to the System folder (frozen ABI, as in v0.1).
    # Same-name files from a previous install are backed up first; the
    # v0.1 DLL names differ, so they stay in place for rollback.
    $systemFiles = @($hostChoice.File) + $coreFiles
    foreach ($systemFile in $systemFiles) {
        $targetPath = Join-Path $systemDir $systemFile.Name
        $record = @{ Path = $targetPath; Backup = $null; HadOriginal = $false }
        if (Test-Path -LiteralPath $targetPath -PathType Leaf) {
            $record.HadOriginal = $true
            $record.Backup = Join-Path $systemDir `
                (New-BackupName -BaseName $systemFile.Name)
            Copy-Item -LiteralPath $targetPath -Destination $record.Backup
            Write-LibrisLog "Previous $($systemFile.Name) backed up to: $($record.Backup)"
        }
        $systemBackups += $record
    }
    $systemDeployStarted = $true
    foreach ($systemFile in $systemFiles) {
        Copy-Item -LiteralPath $systemFile.FullName `
            -Destination (Join-Path $systemDir $systemFile.Name) -Force
    }

    $template = Get-Content -LiteralPath `
        (Join-Path $installerDir 'Libris.ins.template') -Raw -Encoding UTF8
    $insText = $template.Replace('__HOST_DLL__', $hostDllName).Replace('__PLUGIN_VERSION__', $version)
    if ($insText -match '__[A-Z_]+__') {
        throw 'Internal error: .ins template placeholders were not all replaced.'
    }
    if ($insText -notmatch "EditorName\s*=\s*'Libris'" -or
        $insText -notmatch "Name\s*=\s*'Libris'") {
        throw 'Internal error: generated Libris.ins does not register the Libris panel.'
    }
    # Atomic .ins write: stage next to the target, flag before the
    # replace so rollback restores the old registration even if the
    # move itself fails, then rename over. A failed write can never
    # leave a half-written Libris.ins behind.
    $insTempPath = $insPath + '.tmp-' + [Guid]::NewGuid().ToString('N')
    try {
        Set-Content -LiteralPath $insTempPath -Value $insText -Encoding ASCII
        $insWritten = $true
        Move-Item -LiteralPath $insTempPath -Destination $insPath -Force
    } finally {
        if (Test-Path -LiteralPath $insTempPath) {
            Remove-Item -LiteralPath $insTempPath -Force -ErrorAction SilentlyContinue
        }
    }
    if ($hasLegacyIns) {
        Remove-Item -LiteralPath $legacyInsPath -Force
        $legacyInsRemoved = $true
        Write-LibrisLog 'Removed the parallel-name LibrisNext.ins (backup kept above).'
    }

    # Receipt + log line prove exactly which build was installed where.
    $receipt = [ordered]@{
        product                  = 'Libris'
        panel                    = 'Libris'
        version                  = $version
        runtimeRevision          = [string]$release.RuntimeRevision
        runtimeDirectory         = $runtimeDirectory
        installedAt              = (Get-Date).ToString('o')
        altiumExe                = $altium
        adMajor                  = $adMajor
        runtimeDir               = $runtimeDir
        insFile                  = $insPath
        hostDll                  = (Join-Path $systemDir $hostDllName)
        pairedCoreDll            = $pairedCore
        coreDlls                 = @($coreFiles | ForEach-Object { $_.Name })
        previousInsBackup        = $backupIns
        legacyInsBackup          = $backupLegacyIns
        sameVersionRuntimeBackup = $backupRuntime
        logFile                  = $logPath
    }
    $receipt | ConvertTo-Json | Set-Content `
        -LiteralPath (Join-Path $runtimeDir 'install-receipt.json') -Encoding UTF8

    Write-LibrisLog "Libris $version installed successfully."
    Write-LibrisLog "  Runtime : $runtimeDir"
    Write-LibrisLog "  Panel   : Libris ($insPath)"
    Write-LibrisLog "  Host    : $(Join-Path $systemDir $hostDllName)"
    if ($hasOldRuntime) {
        Write-LibrisLog "  Rollback: the v0.1 runtime $oldRuntimeDir was kept untouched."
    }
    if ($backupIns) {
        Write-LibrisLog "  Rollback: restore $backupIns over Libris.ins (AD closed) to return to the previous registration."
    }
    if ($backupRuntime) {
        Write-LibrisLog "  Backup  : $backupRuntime (delete it once the new build is confirmed good)"
    }
    Write-LibrisLog 'Start Altium Designer and open the Libris panel from Panels.'
    Write-LibrisLog "If anything looks wrong, send this log file: $logPath"
} catch {
    $exitCode = 1
    Write-LibrisLog $_.Exception.Message 'ERROR'
    # Roll back to the pre-install state whenever a backup exists. The
    # v0.1 runtime, other backups and user data are never touched here.
    try {
        if ($deployedRuntime -and $runtimeDir -and
            (Test-Path -LiteralPath $runtimeDir)) {
            Remove-Item -LiteralPath $runtimeDir -Recurse -Force
            Write-LibrisLog "Rolled back: removed incomplete runtime $runtimeDir" 'WARN'
        }
        if ($backupRuntime -and (Test-Path -LiteralPath $backupRuntime) -and
            $runtimeDir -and -not (Test-Path -LiteralPath $runtimeDir)) {
            Move-Item -LiteralPath $backupRuntime -Destination $runtimeDir
            Write-LibrisLog "Rolled back: restored previous runtime from $backupRuntime" 'WARN'
        }
        if ($systemDeployStarted) {
            foreach ($record in $systemBackups) {
                if ($record.HadOriginal -and $record.Backup -and
                    (Test-Path -LiteralPath $record.Backup)) {
                    Copy-Item -LiteralPath $record.Backup `
                        -Destination $record.Path -Force
                    Write-LibrisLog "Rolled back: restored $($record.Path)" 'WARN'
                } elseif (-not $record.HadOriginal -and
                    (Test-Path -LiteralPath $record.Path)) {
                    Remove-Item -LiteralPath $record.Path -Force
                    Write-LibrisLog "Rolled back: removed new $($record.Path)" 'WARN'
                }
            }
        }
        if ($insWritten -and $insPath) {
            if ($backupIns -and (Test-Path -LiteralPath $backupIns)) {
                Copy-Item -LiteralPath $backupIns -Destination $insPath -Force
                Write-LibrisLog "Rolled back: restored previous $insPath" 'WARN'
            } elseif (-not $hadIns -and (Test-Path -LiteralPath $insPath)) {
                Remove-Item -LiteralPath $insPath -Force
                Write-LibrisLog "Rolled back: removed new $insPath" 'WARN'
            }
        }
        if ($legacyInsRemoved -and $backupLegacyIns -and
            (Test-Path -LiteralPath $backupLegacyIns)) {
            Copy-Item -LiteralPath $backupLegacyIns `
                -Destination $legacyInsPath -Force
            Write-LibrisLog "Rolled back: restored $legacyInsPath" 'WARN'
        }
    } catch {
        Write-LibrisLog "Rollback also failed: $($_.Exception.Message) Manual recovery: backups are next to the runtime folder; log: $logPath" 'ERROR'
    }
    Write-LibrisLog "Installation FAILED. Nothing was left half-installed if rollback messages above say so. Log: $logPath" 'ERROR'
}
exit $exitCode
