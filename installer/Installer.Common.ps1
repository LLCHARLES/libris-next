# Libris installer shared helpers (Windows PowerShell 5.1 compatible).
# Dot-sourced by Install.ps1 / Uninstall.ps1. No side effects on load
# except defining functions and the log-file variable.

$script:LibrisLogFile = $null

function Initialize-LibrisLog {
    param(
        [string]$LogFile,
        [ValidateSet('install', 'uninstall')][string]$Prefix = 'install'
    )
    if ($LogFile) {
        $script:LibrisLogFile = $LogFile
    } else {
        $dir = Join-Path $env:LOCALAPPDATA 'Libris'
        try {
            if (-not (Test-Path -LiteralPath $dir)) {
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
            }
            $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
            $script:LibrisLogFile = Join-Path $dir "$Prefix-$stamp.log"
        } catch {
            $script:LibrisLogFile = Join-Path $env:TEMP "libris-$Prefix-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"
        }
    }
    $parent = Split-Path -Parent $script:LibrisLogFile
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    return $script:LibrisLogFile
}

function Write-LibrisLog {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('INFO', 'WARN', 'ERROR')][string]$Level = 'INFO'
    )
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    if ($Level -eq 'ERROR') { Write-Host $line -ForegroundColor Red }
    elseif ($Level -eq 'WARN') { Write-Host $line -ForegroundColor Yellow }
    else { Write-Host $line }
    if ($script:LibrisLogFile) {
        try { Add-Content -LiteralPath $script:LibrisLogFile -Value $line -Encoding UTF8 } catch { }
    }
}

function Get-LibrisRelease {
    param([Parameter(Mandatory = $true)][string]$InstallerDir)
    $path = Join-Path $InstallerDir 'Release.psd1'
    if (-not (Test-Path -LiteralPath $path)) { throw "Release.psd1 not found: $path" }
    $data = Import-PowerShellDataFile -Path $path
    foreach ($key in @('Product', 'PanelName', 'Version', 'RuntimeRevision',
                       'RuntimeRoot', 'RuntimeDirectory', 'InsFile',
                       'HostDllPattern', 'CoreDllPattern')) {
        if (-not $data.ContainsKey($key) -or -not $data[$key]) {
            throw "Release.psd1 is missing '$key'."
        }
    }
    # Same-name upgrade invariants: refuse a drifted release file instead
    # of silently installing a parallel panel or a wrong runtime folder.
    if ([string]$data.Product -ne 'Libris' -or [string]$data.PanelName -ne 'Libris' -or
        [string]$data.InsFile -ne 'Libris.ins' -or [string]$data.RuntimeRoot -ne 'Libris') {
        throw 'Release.psd1 does not match the Libris same-name layout (panel Libris, Libris.ins, System\Libris).'
    }
    $expectedRuntime = '{0}-{1}' -f [string]$data.Version, [string]$data.RuntimeRevision
    if ([string]$data.RuntimeDirectory -ne $expectedRuntime) {
        throw "Release.psd1 RuntimeDirectory must be '$expectedRuntime'."
    }
    return $data
}

function Get-PackageRoot {
    # installer\ lives directly under the package root in the release zip.
    param([Parameter(Mandatory = $true)][string]$InstallerDir)
    $root = Split-Path -Parent $InstallerDir
    if (-not (Test-Path -LiteralPath (Join-Path $root 'MANIFEST.sha256'))) {
        throw "MANIFEST.sha256 not found next to the installer folder ($root). Extract the whole zip first; do not run the installer from inside the zip or copy single files."
    }
    return $root
}

function Test-PackageManifest {
    # Verify every file listed in MANIFEST.sha256 exists and hashes match.
    # Returns the number of verified files; throws with a visible list on
    # any mismatch so a truncated/corrupt download fails before touching AD.
    param([Parameter(Mandatory = $true)][string]$PackageRoot)
    $manifestPath = Join-Path $PackageRoot 'MANIFEST.sha256'
    $problems = New-Object System.Collections.Generic.List[string]
    $count = 0
    foreach ($raw in Get-Content -LiteralPath $manifestPath -Encoding UTF8) {
        $line = $raw.Trim()
        if (-not $line -or $line.StartsWith('#')) { continue }
        if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') {
            $problems.Add("Unparseable manifest line: $line"); continue
        }
        $expected = $Matches[1].ToLowerInvariant()
        $relative = $Matches[2].Trim() -replace '/', '\'
        $full = Join-Path $PackageRoot $relative
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
            $problems.Add("Missing file: $relative"); continue
        }
        $actual = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) {
            $problems.Add("Hash mismatch: $relative")
        } else {
            $count++
        }
    }
    if ($count -eq 0) { $problems.Add('Manifest lists no files.') }
    if ($problems.Count -gt 0) {
        throw ("Package verification failed:`n - " + ($problems -join "`n - ") +
               "`nRe-download and re-extract the release zip, then run Install.cmd again.")
    }
    return $count
}

function Find-AltiumCandidates {
    # Auto-find X2.exe. The two AppData roots are where Altium's own
    # installer commonly lands on this project's machines; Program Files
    # is checked as well. Results are de-duplicated, newest first.
    $roots = @('D:\AppData\Altium', 'C:\AppData\Altium')
    if ($env:ProgramFiles) { $roots += (Join-Path $env:ProgramFiles 'Altium') }
    $pf86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if ($pf86) { $roots += (Join-Path $pf86 'Altium') }
    $found = @()
    foreach ($root in $roots) {
        if (Test-Path -LiteralPath $root) {
            $found += Get-ChildItem -LiteralPath $root -Recurse -Filter 'X2.exe' `
                -File -ErrorAction SilentlyContinue
        }
    }
    $unique = $found | Sort-Object FullName -Unique |
        Sort-Object LastWriteTime -Descending
    return @($unique | ForEach-Object { $_.FullName })
}

function Select-AltiumExe {
    param(
        [string]$AltiumExe,
        [switch]$NonInteractive
    )
    if ($AltiumExe) {
        if (-not (Test-Path -LiteralPath $AltiumExe -PathType Leaf)) {
            throw "Altium executable not found: $AltiumExe"
        }
        if ([IO.Path]::GetFileName($AltiumExe) -ne 'X2.exe') {
            throw "Expected Altium Designer's X2.exe, got: $AltiumExe"
        }
        return (Resolve-Path -LiteralPath $AltiumExe).Path
    }
    $candidates = @(Find-AltiumCandidates)
    if ($NonInteractive) {
        if ($candidates.Count -eq 1) { return $candidates[0] }
        if ($candidates.Count -eq 0) {
            throw 'No X2.exe found under D:\AppData\Altium, C:\AppData\Altium or Program Files\Altium. Re-run with -AltiumExe <path to X2.exe>.'
        }
        throw ("Multiple X2.exe found; pick one with -AltiumExe:`n - " + ($candidates -join "`n - "))
    }
    if ($candidates.Count -gt 0) {
        Write-LibrisLog 'Found Altium Designer installation(s):'
        for ($i = 0; $i -lt $candidates.Count; $i++) {
            Write-Host ("  [{0}] {1}" -f ($i + 1), $candidates[$i])
        }
        Write-Host '  [0] Choose a different X2.exe in a file dialog'
        $answer = Read-Host 'Type a number and press Enter (Enter = 1)'
        if ([string]::IsNullOrWhiteSpace($answer)) { return $candidates[0] }
        $index = 0
        if (-not [int]::TryParse($answer.Trim(), [ref]$index) -or
            $index -lt 0 -or $index -gt $candidates.Count) {
            throw "Invalid selection: $answer"
        }
        if ($index -ge 1) { return $candidates[$index - 1] }
    } else {
        Write-LibrisLog 'No X2.exe auto-found; opening a file dialog to pick it.' 'WARN'
    }
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object System.Windows.Forms.OpenFileDialog
    $dialog.Title = 'Select Altium Designer X2.exe'
    $dialog.Filter = 'Altium Designer (X2.exe)|X2.exe|Executable (*.exe)|*.exe'
    $dialog.FileName = 'X2.exe'
    if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) {
        throw 'No X2.exe selected; installation cancelled.'
    }
    if ([IO.Path]::GetFileName($dialog.FileName) -ne 'X2.exe') {
        throw "Expected Altium Designer's X2.exe, got: $($dialog.FileName)"
    }
    return $dialog.FileName
}

function Assert-AltiumClosed {
    param([Parameter(Mandatory = $true)][string]$AltiumExe)
    $running = @(Get-Process -Name 'X2' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and ($_.Path -ieq $AltiumExe) })
    if ($running.Count -gt 0) {
        throw "Altium Designer is still running ($AltiumExe). Close it completely, then run the installer again."
    }
}

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-DirectoryWritable {
    param([Parameter(Mandatory = $true)][string]$Directory)
    if (-not (Test-Path -LiteralPath $Directory)) { return $false }
    $probe = Join-Path $Directory ('.libris-write-test-' + [Guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllText($probe, 'ok')
        Remove-Item -LiteralPath $probe -Force
        return $true
    } catch {
        return $false
    }
}

function Invoke-ElevatedSelf {
    # Re-launch this script elevated, wait, then echo the child's log into
    # this window so elevation never swallows output or errors. Returns
    # the child's exit code.
    param(
        [Parameter(Mandatory = $true)][string]$ScriptPath,
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [Parameter(Mandatory = $true)][string]$LogFile
    )
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $argLine = '-NoProfile -STA -ExecutionPolicy Bypass -File "{0}" {1}' -f `
        $ScriptPath, ($Arguments -join ' ')
    Write-LibrisLog 'Administrator rights are needed for the Altium folder; asking Windows for elevation...'
    try {
        $process = Start-Process -FilePath $powershell -ArgumentList $argLine `
            -Verb RunAs -Wait -PassThru
    } catch {
        throw "Elevation was declined or failed: $($_.Exception.Message) Re-run Install.cmd and approve the Windows prompt, or install into a writable Altium folder."
    }
    Write-Host '----- elevated installer output -----'
    if (Test-Path -LiteralPath $LogFile) {
        Get-Content -LiteralPath $LogFile -Encoding UTF8 | ForEach-Object { Write-Host $_ }
    } else {
        Write-Host '(elevated child produced no log file)'
    }
    Write-Host '----- end of elevated output -----'
    return $process.ExitCode
}

function Get-WebView2RuntimeVersion {
    # Evergreen WebView2 Runtime registers under the EdgeUpdate client key.
    $keys = @(
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
        'HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    )
    foreach ($key in $keys) {
        try {
            $pv = (Get-ItemProperty -LiteralPath $key -Name 'pv' -ErrorAction Stop).pv
            if ($pv -and $pv -ne '0.0.0.0') { return [string]$pv }
        } catch { }
    }
    return $null
}

function Confirm-WebView2Runtime {
    param(
        [switch]$NonInteractive,
        [switch]$RequireWebView2
    )
    $version = Get-WebView2RuntimeVersion
    if ($version) {
        Write-LibrisLog "WebView2 Runtime detected: $version"
        return
    }
    $message = 'Microsoft Edge WebView2 Runtime was NOT detected. The Libris panel needs it. ' +
               'Install the Evergreen Runtime from https://go.microsoft.com/fwlink/p/?LinkId=2124703 ' +
               '(Microsoft Edge WebView2 Runtime, Evergreen Bootstrapper), then start Altium Designer.'
    if ($RequireWebView2) { throw $message }
    Write-LibrisLog $message 'WARN'
    if (-not $NonInteractive) {
        $answer = Read-Host 'Type y to install anyway (panel will not open until the runtime exists), anything else aborts'
        if ($answer -notmatch '^[yY]') {
            throw 'Installation aborted: install the WebView2 Runtime first, then run Install.cmd again.'
        }
    }
}

function Get-RequiredRuntimeFiles {
    # Deployment checklist for <AD System>\Libris\<version>-pcb5\
    # (host/README.md). Release.psd1 is supplied by the installer itself
    # when deploying; every other file must come from the package payload,
    # which mirrors this runtime layout under payload\.
    return @(
        'web\index.html',
        'online\bin\easyeda2altium.exe',
        'online\bin\webview2\WebView2Loader.dll',
        'online\bin\webview2\net462\Microsoft.Web.WebView2.Core.dll',
        'online\bin\webview2\net462\Microsoft.Web.WebView2.WinForms.dll',
        'online\bin\webview2\netcore\Microsoft.Web.WebView2.Core.dll',
        'online\bin\webview2\netcore\Microsoft.Web.WebView2.WinForms.dll'
    )
}

function Get-MissingRuntimeFiles {
    # Returns the checklist entries missing under $Root (empty = complete).
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [switch]$IncludeReleaseFile
    )
    $required = @(Get-RequiredRuntimeFiles)
    if ($IncludeReleaseFile) { $required = @('Release.psd1') + $required }
    $missing = @()
    foreach ($relative in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Root $relative) -PathType Leaf)) {
            $missing += $relative
        }
    }
    return , $missing
}

function Get-AltiumMajorVersion {
    # AD major version from X2.exe version info (0 = could not detect).
    param([Parameter(Mandatory = $true)][string]$AltiumExe)
    try {
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($AltiumExe)
        foreach ($candidate in @($info.ProductVersion, $info.FileVersion)) {
            if ($candidate -and $candidate -match '^(\d+)\.') {
                return [int]$Matches[1]
            }
        }
        if ($info.FileMajorPart -gt 0) { return [int]$info.FileMajorPart }
    } catch { }
    return 0
}

function Select-LibrisHostDll {
    # Pick the thin host DLL for this AD major version from payload\host\.
    # Exact AD match wins; a package carrying a single host DLL is used
    # with Exact=$false so the caller can warn (compatibility install,
    # same wording as v0.1). Anything else is a visible error.
    param(
        [Parameter(Mandatory = $true)][string]$HostDir,
        [Parameter(Mandatory = $true)][string]$Pattern,
        [int]$AdMajor = 0
    )
    $hosts = @()
    if (Test-Path -LiteralPath $HostDir) {
        $hosts = @(Get-ChildItem -LiteralPath $HostDir -Filter $Pattern -File |
            Sort-Object Name)
    }
    if ($hosts.Count -eq 0) {
        throw "Host assembly missing from package: payload\host\$Pattern. This zip is incomplete; re-download the release package."
    }
    if ($AdMajor -gt 0) {
        foreach ($hostFile in $hosts) {
            if ($hostFile.Name -match '-AD(\d+)\.dll$' -and
                [int]$Matches[1] -eq $AdMajor) {
                return @{ File = $hostFile; Exact = $true }
            }
        }
    }
    if ($hosts.Count -eq 1) {
        return @{ File = $hosts[0]; Exact = $false }
    }
    $names = ($hosts | ForEach-Object { $_.Name }) -join ', '
    throw "No host assembly for AD$AdMajor in this package (found: $names). Use the package built for this Altium Designer version."
}

function Assert-HostCorePair {
    # The thin host loads exactly one core by name
    # (HostRuntime.CoreFileName). tools/package.py records that pairing
    # in manifest.json hostCorePairs; refuse to install when the
    # selected host has no pairing entry or its paired core is not in
    # payload\host\ - otherwise the install "succeeds" and AD fails to
    # load the panel. Returns the paired core file name.
    param(
        [Parameter(Mandatory = $true)][string]$PackageRoot,
        [Parameter(Mandatory = $true)][string]$HostDir,
        [Parameter(Mandatory = $true)][string]$HostDllName
    )
    $manifestPath = Join-Path $PackageRoot 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw 'manifest.json not found in the package; the host/core pairing cannot be verified. Re-download the release package.'
    }
    try {
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 |
            ConvertFrom-Json
    } catch {
        throw "manifest.json in the package does not parse ($($_.Exception.Message)); re-download the release package."
    }
    $pairs = @($manifest.hostCorePairs)
    if ($pairs.Count -eq 0 -or -not $pairs[0]) {
        throw 'This package carries no host/core pairing table (manifest.json hostCorePairs); it was not packaged with the current tools/package.py. Re-download the release package.'
    }
    $pair = $pairs | Where-Object { $_.host -eq $HostDllName } |
        Select-Object -First 1
    if (-not $pair -or -not $pair.core) {
        throw "No host/core pairing recorded for $HostDllName in manifest.json; this package is incomplete. Re-download the release package."
    }
    $coreName = [string]$pair.core
    if (-not (Test-Path -LiteralPath (Join-Path $HostDir $coreName) -PathType Leaf)) {
        throw "$HostDllName loads $coreName, but that core DLL is not in payload\host\ (wrong-runtime core only?). This package cannot load in Altium Designer; re-download the release package."
    }
    return $coreName
}

function New-BackupName {
    # Millisecond stamp plus a short random suffix: same-second reruns
    # and several same-name backups in one install must not collide
    # (a collision would fail or silently overwrite a backup).
    param([Parameter(Mandatory = $true)][string]$BaseName)
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
    $suffix = [Guid]::NewGuid().ToString('N').Substring(0, 6)
    return '{0}.backup-{1}-{2}' -f $BaseName, $stamp, $suffix
}
