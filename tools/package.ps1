# Windows release packaging: build web + core (+ converter), collect
# any pre-built thin hosts, then assemble and verify the release zip
# with the cross-platform Python tools. Any failing step stops the
# release with a visible error; a package is only "done" after verify
# passes.
#
# Payload mirrors the runtime directory (installer/README.md):
#   payload/web/index.html, payload/online/bin/easyeda2altium.exe,
#   payload/online/bin/webview2/... (vendored tools/webview2),
#   payload/host/LibrarySearch-<version>-AD<major>.dll (thin host),
#   payload/host/LibrarySearch.Core-<version>*.dll (shared core).
#
# The thin host needs the Altium SDK and is NOT built here: build it
# first on a machine with AD, once per AD major version:
#   host\Build.Host.ps1 -AltiumSystem <AD System dir> -AdMajor 26 ...
# (output host\hosts\AD26\ + host\shared\), then run this script.
# Without a thin host the package is incomplete: pass
# -AllowPlaceholders only for a marked sample package (not installable).
[CmdletBinding()]
param(
    [string]$Version = '0.2.0',
    [string]$ConverterExe,
    [string]$WebView2Dir,
    [switch]$AllowPlaceholders
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Invoke-Step {
    param([string]$Name, [scriptblock]$Body)
    Write-Host "== $Name"
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE." }
}

Push-Location $repo
try {
    Invoke-Step 'web: npm ci' {
        Push-Location web; try { npm ci --no-audit --no-fund } finally { Pop-Location }
    }
    Invoke-Step 'web: npm run build' {
        Push-Location web; try { npm run build } finally { Pop-Location }
    }

    # Core only: AssemblyName in the csproj already yields the frozen
    # name LibrarySearch.Core-<version>-net8.dll. The thin host
    # (LibrarySearch-<version>-AD<major>.dll) comes from Build.Host.ps1.
    Invoke-Step 'host: dotnet build core (Release)' {
        dotnet build host\LibrisNext.Host.csproj -c Release
    }
    $coreDll = Get-ChildItem -Path 'host\bin\Release' -Recurse `
        -Filter "LibrarySearch.Core-$Version*.dll" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $coreDll) {
        throw "LibrarySearch.Core-$Version*.dll not found under host\bin\Release after build."
    }
    $hostDirs = @($coreDll.DirectoryName)
    if (Test-Path -LiteralPath 'host\shared') { $hostDirs += 'host\shared' }
    if (Test-Path -LiteralPath 'host\hosts') {
        $hostDirs += @(Get-ChildItem -LiteralPath 'host\hosts' -Directory |
            ForEach-Object { $_.FullName })
    }
    $thinHosts = @($hostDirs | ForEach-Object {
        Get-ChildItem -LiteralPath $_ -Recurse -Filter "LibrarySearch-$Version-AD*.dll" `
            -File -ErrorAction SilentlyContinue })
    if ($thinHosts.Count -eq 0 -and -not $AllowPlaceholders) {
        throw ("No thin host LibrarySearch-$Version-AD<major>.dll found " +
               "(searched: $($hostDirs -join '; ')). Build it first with " +
               'host\Build.Host.ps1 -AltiumSystem <AD System dir> -AdMajor <major>, ' +
               'or pass -AllowPlaceholders for a marked sample package.')
    }

    if (-not $ConverterExe) {
        # Crate lives in a versioned subdirectory:
        # converter/easyeda2altium-*/Cargo.toml, [[bin]] easyeda2altium.
        $crates = @(Get-ChildItem -Path 'converter\easyeda2altium-*\Cargo.toml' `
            -File -ErrorAction SilentlyContinue)
        if ($crates.Count -ne 1) {
            throw "Expected exactly one converter\easyeda2altium-*\Cargo.toml, found $($crates.Count)."
        }
        $crateDir = $crates[0].DirectoryName
        # --locked everywhere (converter/README.md): the shipped binary
        # must come from the committed Cargo.lock, and the converter
        # tests gate the release build on the packaging machine too,
        # not only in CI.
        Invoke-Step "converter: cargo test --release --locked ($crateDir)" {
            Push-Location $crateDir; try { cargo test --release --locked } finally { Pop-Location }
        }
        Invoke-Step "converter: cargo build --release --locked ($crateDir)" {
            Push-Location $crateDir; try { cargo build --release --locked } finally { Pop-Location }
        }
        $built = Join-Path $crateDir 'target\release\easyeda2altium.exe'
        if (-not (Test-Path -LiteralPath $built)) {
            throw "Converter binary not found after cargo build: $built"
        }
        $ConverterExe = $built
    }

    if (-not $WebView2Dir) { $WebView2Dir = 'tools\webview2' }
    if (-not (Test-Path -LiteralPath (Join-Path $WebView2Dir 'WebView2Loader.dll'))) {
        throw "WebView2 assemblies not found under $WebView2Dir (see tools\webview2\README.md)."
    }

    $python = (Get-Command python -ErrorAction SilentlyContinue).Source
    if (-not $python) { $python = (Get-Command py -ErrorAction SilentlyContinue).Source }
    if (-not $python) { throw 'Python 3 not found on PATH; packaging needs it for tools\package.py.' }

    $packageArgs = @('tools\package.py', '--version', $Version,
                     '--converter', $ConverterExe,
                     '--webview2-dir', $WebView2Dir)
    foreach ($dir in $hostDirs) { $packageArgs += @('--host-dir', $dir) }
    if ($AllowPlaceholders) { $packageArgs += '--allow-placeholders' }
    Invoke-Step 'package: assemble zip + SHA256 manifest' { & $python @packageArgs }

    $verifyArgs = @('tools\verify_package.py', "dist\LibrisNext-v$Version.zip")
    if ($AllowPlaceholders) { $verifyArgs += '--allow-placeholders' }
    Invoke-Step 'verify: check the finished zip itself' { & $python @verifyArgs }

    Write-Host "Release package ready: dist\LibrisNext-v$Version.zip"
    if ($AllowPlaceholders) {
        Write-Host 'WARNING: placeholder package - marked as such, not installable.' -ForegroundColor Yellow
    }
} finally {
    Pop-Location
}
