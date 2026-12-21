# Libris uninstaller for the 0.2.0 build. Scope is deliberately narrow:
# it only moves System\Libris\0.2.0-pcb5\ and, when Libris.ins still
# points at the 0.2.0 host DLL, that registration file into a timestamped
# backup folder, so the uninstall itself is reversible. It never touches
# the v0.1 runtime (System\Libris\0.1.0-pcb5), install backups, the host/
# core DLLs in System, or user data in Documents\Libris and
# %LOCALAPPDATA%\Libris.
[CmdletBinding()]
param(
    [string]$AltiumExe,
    [switch]$NonInteractive,
    [switch]$DryRun,
    [switch]$ElevatedChild,
    [string]$LogFile
)

$ErrorActionPreference = 'Stop'
$installerDir = $PSScriptRoot
. (Join-Path $installerDir 'Installer.Common.ps1')

$logPath = Initialize-LibrisLog -LogFile $LogFile -Prefix 'uninstall'
$exitCode = 0
try {
    $release = Get-LibrisRelease -InstallerDir $installerDir
    $version = [string]$release.Version
    $runtimeDirectory = [string]$release.RuntimeDirectory
    Write-LibrisLog "Libris $version uninstaller starting. Log: $logPath"
    Write-LibrisLog 'Only the 0.2.0-pcb5 runtime and its Libris.ins registration will be moved.'
    Write-LibrisLog 'The v0.1 runtime, backups and data in Documents\Libris and %LOCALAPPDATA%\Libris will be kept.'

    $altium = Select-AltiumExe -AltiumExe $AltiumExe -NonInteractive:$NonInteractive
    Write-LibrisLog "Altium Designer: $altium"
    Assert-AltiumClosed -AltiumExe $altium

    $systemDir = Join-Path (Split-Path -Parent $altium) 'System'
    $runtimeDir = Join-Path (Join-Path $systemDir ([string]$release.RuntimeRoot)) `
        $runtimeDirectory
    $insPath = Join-Path $systemDir ([string]$release.InsFile)
    $hasRuntime = Test-Path -LiteralPath $runtimeDir
    $hasIns = Test-Path -LiteralPath $insPath -PathType Leaf
    # The registration is ours only while it points at a 0.2.0 host DLL.
    # A Libris.ins pointing at the v0.1 host (or another plugin) is left
    # exactly as it is.
    $insIsOurs = $false
    if ($hasIns) {
        $insContent = Get-Content -LiteralPath $insPath -Raw -Encoding UTF8
        $hostPattern = "EditorExePath\s*=\s*'LibrarySearch-" +
            [regex]::Escape($version) + "-AD\d+\.dll'"
        $insIsOurs = ($insContent -match "EditorName\s*=\s*'Libris'") -and
            ($insContent -match $hostPattern)
    }
    if (-not $hasRuntime -and -not $insIsOurs) {
        Write-LibrisLog "Libris $version is not installed in this Altium Designer; nothing to do." 'WARN'
        if ($hasIns) {
            Write-LibrisLog "The existing $insPath does not point at the $version host and was left untouched." 'WARN'
        }
        exit 0
    }
    if ($DryRun) {
        if ($insIsOurs) {
            Write-LibrisLog "Dry run: would move $insPath into a backup folder."
        } elseif ($hasIns) {
            Write-LibrisLog "Dry run: $insPath does not point at the $version host; it would be left untouched."
        }
        if ($hasRuntime) {
            Write-LibrisLog "Dry run: would move $runtimeDir into a backup folder."
        }
        Write-LibrisLog 'Dry run: the v0.1 runtime, backups, System DLLs and user data would not be touched.'
        Write-LibrisLog 'Dry run finished. No changes made.'
        exit 0
    }
    if (-not (Test-DirectoryWritable -Directory $systemDir)) {
        if ($ElevatedChild -or (Test-IsAdministrator)) {
            throw "Cannot write to $systemDir even with administrator rights. Check folder permissions/antivirus, then retry. Nothing was changed."
        }
        $childArgs = @('-ElevatedChild', '-NonInteractive', '-LogFile', ('"{0}"' -f $logPath),
                       '-AltiumExe', ('"{0}"' -f $altium))
        $childExit = Invoke-ElevatedSelf -ScriptPath $PSCommandPath `
            -Arguments $childArgs -LogFile $logPath
        exit $childExit
    }

    $backupDir = Join-Path $systemDir `
        ("Libris-$version-uninstalled-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    if ($insIsOurs) {
        Move-Item -LiteralPath $insPath `
            -Destination (Join-Path $backupDir ([string]$release.InsFile))
        Write-LibrisLog "Moved panel registration to: $backupDir"
    } elseif ($hasIns) {
        Write-LibrisLog "Left $insPath untouched: it does not point at the $version host." 'WARN'
    }
    if ($hasRuntime) {
        Move-Item -LiteralPath $runtimeDir `
            -Destination (Join-Path $backupDir $runtimeDirectory)
        Write-LibrisLog "Moved runtime to: $backupDir"
    }
    Write-LibrisLog "Libris $version uninstalled. Start Altium Designer to confirm the panel state."
    Write-LibrisLog "To undo, close AD and move $runtimeDirectory back under $(Join-Path $systemDir ([string]$release.RuntimeRoot)) and Libris.ins back into $systemDir, or simply run Install.cmd again."
    Write-LibrisLog 'To roll back to v0.1 instead, restore the backed-up previous Libris.ins (see the install log/receipt); the v0.1 runtime was kept.'
    Write-LibrisLog 'Your libraries/settings in Documents\Libris and %LOCALAPPDATA%\Libris were kept.'
} catch {
    $exitCode = 1
    Write-LibrisLog $_.Exception.Message 'ERROR'
    Write-LibrisLog "Uninstall FAILED. Log: $logPath" 'ERROR'
}
exit $exitCode
