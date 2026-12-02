<#
.SYNOPSIS
  Builds a self-contained MSIX for Quick Audio Switcher.

.DESCRIPTION
  1. dotnet publish (Release, win-x64, self-contained, ReadyToRun, no PDBs)
  2. Syncs QuickAudioSwitcher.deps.json with pruned runtime files and verifies all listed assets exist
  3. Scans src/ and layout/ for forbidden third-party payment links (Store policy 10.8.2)
  4. Copies Store assets + manifest into a clean layout, stamping version from Directory.Build.props
  5. Runs QuickAudioSwitcher.exe --smoke-test before packing
  6. makepri -> resources.pri
  7. makeappx -> artifacts\QuickAudioSwitcher_<version>_x64.msix (Store)
                 or artifacts\QuickAudioSwitcher_<version>_x64_SIDELOAD_DO_NOT_SUBMIT.msix (Sideload)
  8. Prints top 15 largest files in MSIX and enforces -SizeBudgetMiB

  The source Package.appxmanifest is never modified.

.EXAMPLE
  .\build\package.ps1
  .\build\package.ps1 -Mode Store -SizeBudgetMiB 66
  .\build\package.ps1 -Mode Sideload -CertThumbprint 82F34B334FE0D4EDD0E4604636245FCB4437DC88
#>
[CmdletBinding()]
param(
    [ValidateSet("Store", "Sideload")]
    [string]$Mode = "Store",
    [double]$SizeBudgetMiB = 66,
    [string]$CertThumbprint = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root      = Split-Path -Parent $PSScriptRoot
$appProj   = Join-Path $root "src\QuickAudioSwitcher\QuickAudioSwitcher.csproj"
$manifest  = Join-Path $root "src\QuickAudioSwitcher\Package.appxmanifest"
$assetsSrc = Join-Path $root "src\QuickAudioSwitcher\Assets"
$artifacts = Join-Path $root "artifacts"
$layout    = Join-Path $artifacts "layout"

if ($Mode -eq "Sideload" -and [string]::IsNullOrWhiteSpace($CertThumbprint)) {
    throw "Sideload mode requires -CertThumbprint."
}

# --- Version (single source of truth: QasVersion, fallback Version) ---
[xml]$props = Get-Content (Join-Path $root "Directory.Build.props") -Raw
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.QasVersion } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) {
    $version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
}
$version = $version.Trim()
if ($version -match '^\d+\.\d+\.\d+$') {
    $packageVersion = "$version.0"
} elseif ($version -match '^\d+\.\d+\.\d+\.\d+$') {
    $packageVersion = $version
} else {
    throw "Version '$version' in Directory.Build.props must be X.Y.Z or X.Y.Z.W"
}
Write-Host "==> Quick Audio Switcher $packageVersion (Mode: $Mode, Budget: $SizeBudgetMiB MiB)" -ForegroundColor Cyan

# --- Locate Windows SDK tools (Windows Kits first, then NuGet BuildTools) ---
function Find-SdkTool([string]$name) {
    $candidates = @()
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path $kits) { $candidates += Get-ChildItem $kits -Recurse -Filter $name -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\' } }
    $nuget = Join-Path $env:USERPROFILE ".nuget\packages\microsoft.windows.sdk.buildtools"
    if (Test-Path $nuget) { $candidates += Get-ChildItem $nuget -Recurse -Filter $name -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match '\\x64\\' } }
    $tool = $candidates | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $tool) { throw "$name not found. Install the Windows SDK or restore Microsoft.Windows.SDK.BuildTools." }
    return $tool.FullName
}
$makepri  = Find-SdkTool "makepri.exe"
$makeappx = Find-SdkTool "makeappx.exe"

# --- 1. Publish ---
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force $layout | Out-Null

Write-Host "==> dotnet publish (self-contained)" -ForegroundColor Cyan
dotnet publish $appProj -c $Configuration -r win-x64 --self-contained true `
    -p:Platform=x64 -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false `
    -o $layout -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Sanity check: the package must carry its own runtime
if (-not (Test-Path (Join-Path $layout "coreclr.dll")))   { throw "coreclr.dll missing - publish is not self-contained" }
if (-not (Test-Path (Join-Path $layout "PresentationFramework.dll"))) { throw "WPF runtime missing - publish is not self-contained" }
if (-not (Test-Path (Join-Path $layout "vi\QuickAudioSwitcher.resources.dll"))) { throw "Vietnamese satellite missing from layout" }
Get-ChildItem $layout -Filter *.pdb -Recurse | Remove-Item -Force

# --- 2. Sync QuickAudioSwitcher.deps.json with pruned runtime files ---
$depsPath = Join-Path $layout "QuickAudioSwitcher.deps.json"
if (-not (Test-Path $depsPath)) { throw "QuickAudioSwitcher.deps.json missing from layout" }

Write-Host "==> syncing QuickAudioSwitcher.deps.json" -ForegroundColor Cyan
$removedFilePrefixes = @(
    "System.Windows.Forms",
    "System.Windows.Forms.Design",
    "System.Windows.Forms.Primitives",
    "System.Windows.Forms.Design.Editors",
    "Microsoft.VisualBasic.Forms",
    "Microsoft.VisualBasic",
    "System.Design",
    "System.Drawing.Design",
    "createdump",
    "mscordbi",
    "mscordaccore",
    "Microsoft.DiaSymReader.Native.amd64"
)

function Test-IsPrunedAsset([string]$assetKey) {
    $fileName = [System.IO.Path]::GetFileName($assetKey)
    $stem = [System.IO.Path]::GetFileNameWithoutExtension($fileName)
    if ($stem.EndsWith(".resources", [System.StringComparison]::OrdinalIgnoreCase)) {
        $stem = $stem.Substring(0, $stem.Length - ".resources".Length)
    }
    if ($stem.StartsWith("mscordaccore_amd64_", [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    foreach ($prefix in $removedFilePrefixes) {
        if ($stem.Equals($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }
    return $false
}

function Test-AssetExistsInLayout([string]$assetKey, [string]$section) {
    $normalized = $assetKey -replace '/', '\'
    if (Test-Path (Join-Path $layout $normalized)) { return $true }
    $fileName = [System.IO.Path]::GetFileName($normalized)
    if ($section -eq "resources") {
        # Satellite resources live under <locale>\<fileName>
        $parent = Split-Path -Parent $normalized
        $locale = Split-Path -Leaf $parent
        if ($locale -and (Test-Path (Join-Path $layout (Join-Path $locale $fileName)))) { return $true }
        return $false
    }
    if (Test-Path (Join-Path $layout $fileName)) { return $true }
    return $false
}

$depsJson = Get-Content $depsPath -Raw | ConvertFrom-Json
$strippedCount = 0
$referencedLibraries = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

foreach ($targetProp in $depsJson.targets.PSObject.Properties) {
    $targetObj = $targetProp.Value
    $emptyLibs = @()
    foreach ($libProp in $targetObj.PSObject.Properties) {
        $libName = $libProp.Name
        $libObj = $libProp.Value
        $hadAnySection = $false
        foreach ($section in @("runtime", "native", "resources")) {
            if ($null -ne $libObj.PSObject.Properties[$section]) {
                $hadAnySection = $true
                $secObj = $libObj.$section
                $toRemove = @()
                foreach ($assetProp in $secObj.PSObject.Properties) {
                    $key = $assetProp.Name
                    if ((Test-IsPrunedAsset $key) -or ($section -eq "resources" -and -not (Test-AssetExistsInLayout $key $section))) {
                        $toRemove += $key
                    }
                }
                foreach ($k in $toRemove) {
                    $secObj.PSObject.Properties.Remove($k)
                    $strippedCount++
                }
            }
        }
        $hasRemaining = $false
        foreach ($section in @("runtime", "native", "resources")) {
            if ($null -ne $libObj.PSObject.Properties[$section] -and ($libObj.$section.PSObject.Properties | Measure-Object).Count -gt 0) {
                $hasRemaining = $true
                break
            }
        }
        if ($hadAnySection -and -not $hasRemaining -and $null -eq $libObj.PSObject.Properties["dependencies"]) {
            $emptyLibs += $libName
        } else {
            [void]$referencedLibraries.Add($libName)
        }
    }
    foreach ($emptyLib in $emptyLibs) {
        $targetObj.PSObject.Properties.Remove($emptyLib)
    }
}

# Remove orphaned libraries from top-level libraries map if no longer referenced in any target
if ($null -ne $depsJson.libraries) {
    $orphanLibs = @()
    foreach ($libProp in $depsJson.libraries.PSObject.Properties) {
        if (-not $referencedLibraries.Contains($libProp.Name)) {
            $orphanLibs += $libProp.Name
        }
    }
    foreach ($orphan in $orphanLibs) {
        $depsJson.libraries.PSObject.Properties.Remove($orphan)
    }
}

# Verify every remaining runtime/native/resources asset exists in layout
$missingAssets = @()
foreach ($targetProp in $depsJson.targets.PSObject.Properties) {
    foreach ($libProp in $targetProp.Value.PSObject.Properties) {
        $libObj = $libProp.Value
        foreach ($section in @("runtime", "native", "resources")) {
            if ($null -ne $libObj.PSObject.Properties[$section]) {
                foreach ($assetProp in $libObj.$section.PSObject.Properties) {
                    if (-not (Test-AssetExistsInLayout $assetProp.Name $section)) {
                        $missingAssets += "$($libProp.Name) [$section]: $($assetProp.Name)"
                    }
                }
            }
        }
    }
}
if ($missingAssets.Count -gt 0) {
    Write-Host "Missing assets referenced by QuickAudioSwitcher.deps.json:" -ForegroundColor Red
    $missingAssets | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    throw "deps.json verification failed ($($missingAssets.Count) missing asset(s))"
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($depsPath, ($depsJson | ConvertTo-Json -Depth 100), $utf8NoBom)
Write-Host "  deps.json synced ($strippedCount pruned entries removed, 0 missing assets)" -ForegroundColor DarkGray

# --- 3. Store Policy 10.8.2 scan (forbidden external payment links) ---
Write-Host "==> scanning src/ and layout/ for forbidden payment links" -ForegroundColor Cyan
$forbiddenPattern = '(?i)(paypal|buymeacoffee|ko-fi|patreon)'
$srcFiles = Get-ChildItem (Join-Path $root "src") -Recurse -File | Where-Object {
    $_.FullName -notmatch '\\(bin|obj)\\' -and
    $_.Extension -in @('.cs', '.xaml', '.resx', '.json', '.xml', '.appxmanifest', '.csproj', '.md', '.txt')
}
$layoutScanFiles = Get-ChildItem $layout -Recurse -File | Where-Object {
    $_.Name -like 'QuickAudioSwitcher*' -or
    $_.Extension -in @('.json', '.xml', '.appxmanifest', '.txt')
}
$hits = @()
if ($srcFiles) {
    $hits += $srcFiles | Select-String -Pattern $forbiddenPattern -ErrorAction SilentlyContinue
}
if ($layoutScanFiles) {
    $hits += $layoutScanFiles | Select-String -Pattern $forbiddenPattern -ErrorAction SilentlyContinue
}
if ($hits.Count -gt 0) {
    Write-Host "Store Policy 10.8.2 violation: forbidden payment keyword detected!" -ForegroundColor Red
    $hits | ForEach-Object { Write-Host "  $($_.Path):$($_.LineNumber): $($_.Line.Trim())" -ForegroundColor Red }
    throw "Build blocked by Store Policy 10.8.2 payment link check."
}
Write-Host "  0 forbidden payment link hits" -ForegroundColor DarkGray

# --- 4. Optional binary signing for Sideload mode ---
if ($Mode -eq "Sideload") {
    $signtool = Find-SdkTool "signtool.exe"
    $ours = Get-ChildItem $layout -Recurse -Include "QuickAudioSwitcher*.dll", "QuickAudioSwitcher*.exe"
    Write-Host "==> signing $($ours.Count) app binaries (Sideload)" -ForegroundColor Cyan
    & $signtool sign /fd SHA256 /sha1 $CertThumbprint $ours.FullName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "signtool (binaries) failed" }
}

# --- 5. Assets + stamped manifest ---
$assetsDst = Join-Path $layout "Assets"
New-Item -ItemType Directory -Force $assetsDst | Out-Null
Copy-Item (Join-Path $assetsSrc "*.png") $assetsDst -Force

$pluginArtifact = Join-Path $artifacts "com.mtdstudio.quickaudioswitcher.streamDeckPlugin"
if (Test-Path $pluginArtifact) {
    Copy-Item $pluginArtifact $layout -Force
}

[xml]$m = Get-Content $manifest -Raw
$m.Package.Identity.Version = $packageVersion
if ($Mode -eq "Sideload") {
    $cert = Get-Item "Cert:\CurrentUser\My\$CertThumbprint" -ErrorAction SilentlyContinue
    if (-not $cert) { $cert = Get-Item "Cert:\LocalMachine\My\$CertThumbprint" -ErrorAction SilentlyContinue }
    if (-not $cert) { throw "Certificate with thumbprint '$CertThumbprint' not found in CurrentUser\My or LocalMachine\My." }
    $m.Package.Identity.Publisher = $cert.Subject
} else {
    # Store mode: assert Partner Center Publisher and Version
    if ($m.Package.Identity.Publisher -notlike "CN=F6CFEAEE-*") {
        throw "Store mode requires Partner Center Publisher starting with 'CN=F6CFEAEE-', found '$($m.Package.Identity.Publisher)'."
    }
    if ($m.Package.Identity.Version -ne $packageVersion) {
        throw "Manifest Version '$($m.Package.Identity.Version)' does not match QasVersion '$packageVersion'."
    }
}
$layoutManifest = Join-Path $layout "AppxManifest.xml"
$m.Save($layoutManifest)

# --- 6. Smoke test before makeappx ---
Write-Host "==> running QuickAudioSwitcher.exe --smoke-test" -ForegroundColor Cyan
& (Join-Path $layout "QuickAudioSwitcher.exe") --smoke-test
if ($LASTEXITCODE -ne 0) {
    throw "QuickAudioSwitcher.exe --smoke-test failed with exit code $LASTEXITCODE"
}

# --- 7. resources.pri ---
Write-Host "==> makepri" -ForegroundColor Cyan
$priConfig = Join-Path $artifacts "priconfig.xml"
& $makepri createconfig /cf $priConfig /dq "lang-en-US" /pv 10.0.0 /o | Out-Null
& $makepri new /pr $layout /cf $priConfig /of (Join-Path $layout "resources.pri") /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri failed" }

# --- 8. Pack ---
if ($Mode -eq "Sideload") {
    $msix = Join-Path $artifacts "QuickAudioSwitcher_${packageVersion}_x64_SIDELOAD_DO_NOT_SUBMIT.msix"
} else {
    $msix = Join-Path $artifacts "QuickAudioSwitcher_${packageVersion}_x64.msix"
}
Write-Host "==> makeappx pack ($Mode)" -ForegroundColor Cyan
& $makeappx pack /d $layout /p $msix /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

# --- 9. Signing for Sideload mode ---
if ($Mode -eq "Sideload") {
    $signtool = Find-SdkTool "signtool.exe"
    Write-Host "==> signtool (MSIX)" -ForegroundColor Cyan
    & $signtool sign /fd SHA256 /sha1 $CertThumbprint $msix
    if ($LASTEXITCODE -ne 0) { throw "signtool failed" }
}

# --- 10. Report top 15 largest files in MSIX & enforce size budget ---
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
try {
    Write-Host "==> Top 15 largest files in MSIX (by compressed size):" -ForegroundColor Cyan
    $zip.Entries |
        Sort-Object CompressedLength -Descending |
        Select-Object -First 15 |
        ForEach-Object {
            $compMiB = [math]::Round($_.CompressedLength / 1MB, 2)
            $rawMiB  = [math]::Round($_.Length / 1MB, 2)
            Write-Host ("  {0,6:N2} MiB compressed ({1,6:N2} MiB raw)  {2}" -f $compMiB, $rawMiB, $_.FullName)
        }
} finally {
    $zip.Dispose()
}

$sizeMiB = [math]::Round((Get-Item $msix).Length / 1MB, 2)
if ($sizeMiB -gt $SizeBudgetMiB) {
    throw "MSIX size $sizeMiB MiB exceeds budget of $SizeBudgetMiB MiB ($msix)"
}

Write-Host "SUCCESS: $msix ($sizeMiB MiB / budget $SizeBudgetMiB MiB)" -ForegroundColor Green
