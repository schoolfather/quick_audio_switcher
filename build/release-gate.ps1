<#
.SYNOPSIS
  One-command Release Gate for Quick Audio Switcher (Windows PowerShell 5.1+).

.DESCRIPTION
  Runs the full pre-release verification pipeline in order and exits non-zero on any failure:
    Step 1: Git whitespace/conflict check (git diff --check) + Store Policy 10.8.2 source scan
    Step 2: Strict Debug build (QuickAudioSwitcher.sln, -p:TreatWarningsAsErrors=true)
    Step 3: Strict Release build (QuickAudioSwitcher.csproj, -p:TreatWarningsAsErrors=true)
    Step 4: Automated test suite (QuickAudioSwitcher.Tests, --no-build)
    Step 5: Release CLI & --smoke-test verification with isolated temp QAS_TEST_CONFIG_DIRECTORY
    Step 6: (Opt-in -Package) MSIX packaging via build/package.ps1 + MSIX existence & < 66 MiB budget check

.EXAMPLE
  .\build\release-gate.ps1
  .\build\release-gate.ps1 -TestFilter "LocalApiServer"
  .\build\release-gate.ps1 -SkipTests -SkipGitCheck
  .\build\release-gate.ps1 -Package
  .\build\release-gate.ps1 -Package -PackageMode Sideload -CertThumbprint <THUMBPRINT>
#>
[CmdletBinding()]
param(
    [switch]$SkipGitCheck,
    [switch]$SkipTests,
    [string]$TestFilter = "",
    [switch]$Package,
    [ValidateSet("Store", "Sideload")]
    [string]$PackageMode = "Store",
    [double]$SizeBudgetMiB = 66,
    [string]$CertThumbprint = "",
    [int]$CliTimeoutSeconds = 30
)

$ErrorActionPreference = "Stop"

$root          = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$slnPath       = Join-Path $root "QuickAudioSwitcher.sln"
$appProjPath   = Join-Path $root "src\QuickAudioSwitcher\QuickAudioSwitcher.csproj"
$testProjPath  = Join-Path $root "src\QuickAudioSwitcher.Tests\QuickAudioSwitcher.Tests.csproj"
$propsPath     = Join-Path $root "Directory.Build.props"
$packageScript = Join-Path $PSScriptRoot "package.ps1"
$releaseExe    = Join-Path $root "src\QuickAudioSwitcher\bin\Release\net8.0-windows10.0.19041.0\QuickAudioSwitcher.exe"
$artifactsDir  = Join-Path $root "artifacts"

if ($Package -and $PackageMode -eq "Sideload" -and [string]::IsNullOrWhiteSpace($CertThumbprint)) {
    Write-Host "ERROR: -Package with -PackageMode Sideload requires -CertThumbprint." -ForegroundColor Red
    exit 1
}
if ($SizeBudgetMiB -le 0) {
    Write-Host "ERROR: -SizeBudgetMiB must be greater than 0." -ForegroundColor Red
    exit 1
}
if ($CliTimeoutSeconds -le 0) {
    Write-Host "ERROR: -CliTimeoutSeconds must be greater than 0." -ForegroundColor Red
    exit 1
}

function Format-CommandArguments {
    param([string[]]$Arguments)
    $formatted = New-Object System.Collections.Generic.List[string]
    foreach ($arg in $Arguments) {
        if ($null -eq $arg -or $arg.Length -eq 0) {
            $formatted.Add('""')
        } elseif ($arg -match '[\s"]') {
            $escaped = $arg -replace '(\\*)"', '$1$1\"'
            $escaped = $escaped -replace '(\\+)$', '$1$1'
            $formatted.Add('"' + $escaped + '"')
        } else {
            $formatted.Add($arg)
        }
    }
    return ($formatted -join " ")
}

function Invoke-NativeCaptured {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = $root,
        [hashtable]$EnvironmentOverrides = @{},
        [int]$TimeoutSeconds = 60
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = Format-CommandArguments -Arguments $Arguments
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    foreach ($key in $EnvironmentOverrides.Keys) {
        $psi.EnvironmentVariables[$key] = [string]$EnvironmentOverrides[$key]
    }

    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    try {
        if (-not $proc.Start()) {
            throw "Failed to start process: $FilePath"
        }

        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()

        $timeoutMs = $TimeoutSeconds * 1000
        if (-not $proc.WaitForExit($timeoutMs)) {
            try { $proc.Kill() } catch { }
            throw "Process timed out after ${TimeoutSeconds}s: $FilePath $($psi.Arguments)"
        }
        # Ensure async output/error buffers flush completely
        $proc.WaitForExit()

        return [pscustomobject]@{
            ExitCode = $proc.ExitCode
            StdOut   = $stdoutTask.GetAwaiter().GetResult()
            StdErr   = $stderrTask.GetAwaiter().GetResult()
        }
    } finally {
        $proc.Dispose()
    }
}

function Get-QasPackageVersion {
    param([string]$PropsFile)
    if (-not (Test-Path -LiteralPath $PropsFile)) {
        throw "Directory.Build.props not found at '$PropsFile'."
    }
    [xml]$props = Get-Content -LiteralPath $PropsFile -Raw
    $version = ($props.Project.PropertyGroup | ForEach-Object { $_.QasVersion } | Where-Object { $_ } | Select-Object -First 1)
    if (-not $version) {
        $version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    }
    if (-not $version) {
        throw "Could not find <QasVersion> or <Version> in '$PropsFile'."
    }
    $version = $version.Trim()
    if ($version -match '^\d+\.\d+\.\d+$') {
        return "$version.0"
    }
    if ($version -match '^\d+\.\d+\.\d+\.\d+$') {
        return $version
    }
    throw "Version '$version' in Directory.Build.props must be X.Y.Z or X.Y.Z.W."
}

$stepResults = New-Object System.Collections.Generic.List[object]
$totalWatch  = [System.Diagnostics.Stopwatch]::StartNew()

function Invoke-GateStep {
    param(
        [int]$StepNumber,
        [int]$TotalSteps,
        [string]$Title,
        [switch]$Skip,
        [string]$SkipReason = "",
        [scriptblock]$Action
    )

    Write-Host ""
    Write-Host ("=== [Step {0}/{1}] {2} ===" -f $StepNumber, $TotalSteps, $Title) -ForegroundColor Cyan

    if ($Skip) {
        Write-Host ("  SKIPPED: {0}" -f $SkipReason) -ForegroundColor Yellow
        $stepResults.Add([pscustomobject]@{
            Step     = "Step $StepNumber"
            Title    = $Title
            Status   = "SKIP"
            Duration = "0.00s"
            Detail   = $SkipReason
        })
        return
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $ctx = @{ Detail = "" }
    try {
        & $Action $ctx
        $sw.Stop()
        $elapsed = "{0:N2}s" -f $sw.Elapsed.TotalSeconds
        $detailText = [string]$ctx.Detail
        Write-Host ("  PASS ({0}){1}" -f $elapsed, $(if ($detailText) { " - $detailText" } else { "" })) -ForegroundColor Green
        $stepResults.Add([pscustomobject]@{
            Step     = "Step $StepNumber"
            Title    = $Title
            Status   = "PASS"
            Duration = $elapsed
            Detail   = $detailText
        })
    } catch {
        $sw.Stop()
        $elapsed = "{0:N2}s" -f $sw.Elapsed.TotalSeconds
        $msg = $_.Exception.Message
        Write-Host ("  FAIL ({0}) - {1}" -f $elapsed, $msg) -ForegroundColor Red
        $stepResults.Add([pscustomobject]@{
            Step     = "Step $StepNumber"
            Title    = $Title
            Status   = "FAIL"
            Duration = $elapsed
            Detail   = $msg
        })
        throw
    }
}

function Write-GateSummary {
    param([bool]$Succeeded)
    $totalWatch.Stop()
    Write-Host ""
    Write-Host "==================== RELEASE GATE SUMMARY ====================" -ForegroundColor Cyan
    foreach ($r in $stepResults) {
        $color = "Gray"
        if ($r.Status -eq "PASS") { $color = "Green" }
        elseif ($r.Status -eq "FAIL") { $color = "Red" }
        elseif ($r.Status -eq "SKIP") { $color = "Yellow" }

        $line = ("  {0,-6} [{1,-4}] {2,7}  {3}" -f $r.Step, $r.Status, $r.Duration, $r.Title)
        if (-not [string]::IsNullOrWhiteSpace($r.Detail)) {
            $line = "$line ($($r.Detail))"
        }
        Write-Host $line -ForegroundColor $color
    }
    Write-Host ("--------------------------------------------------------------") -ForegroundColor Cyan
    $totalElapsed = "{0:N2}s" -f $totalWatch.Elapsed.TotalSeconds
    if ($Succeeded) {
        Write-Host ("RELEASE GATE PASSED in {0}" -f $totalElapsed) -ForegroundColor Green
    } else {
        Write-Host ("RELEASE GATE FAILED after {0}" -f $totalElapsed) -ForegroundColor Red
    }
}

$qasVersion = Get-QasPackageVersion -PropsFile $propsPath
Write-Host "Quick Audio Switcher Release Gate (v$qasVersion)" -ForegroundColor Cyan
Write-Host "Workspace: $root" -ForegroundColor DarkGray

$totalSteps = 6
$gateSucceeded = $false
Push-Location -LiteralPath $root
try {
    # Step 1: Git diff --check + Store Policy 10.8.2 source scan
    Invoke-GateStep -StepNumber 1 -TotalSteps $totalSteps -Title "Git diff --check & Store Policy 10.8.2 scan" -Action {
        param($ctx)
        $details = New-Object System.Collections.Generic.List[string]

        if ($SkipGitCheck) {
            Write-Host "  Skipping git diff --check (-SkipGitCheck)." -ForegroundColor Yellow
            $details.Add("git skipped")
        } else {
            $gitCmd = Get-Command git -ErrorAction SilentlyContinue
            if (-not $gitCmd) {
                throw "git executable not found on PATH."
            }
            $gitSafeDir = $root -replace '\\', '/'

            $diffRes = Invoke-NativeCaptured -FilePath $gitCmd.Source -Arguments @("-c", "safe.directory=$gitSafeDir", "diff", "--check") -TimeoutSeconds 30
            if ($diffRes.ExitCode -ne 0) {
                if (-not [string]::IsNullOrWhiteSpace($diffRes.StdOut)) {
                    Write-Host $diffRes.StdOut.TrimEnd() -ForegroundColor Red
                }
                if (-not [string]::IsNullOrWhiteSpace($diffRes.StdErr)) {
                    Write-Host $diffRes.StdErr.TrimEnd() -ForegroundColor Red
                }
                throw "git diff --check failed with exit code $($diffRes.ExitCode)."
            }

            $cachedRes = Invoke-NativeCaptured -FilePath $gitCmd.Source -Arguments @("-c", "safe.directory=$gitSafeDir", "diff", "--cached", "--check") -TimeoutSeconds 30
            if ($cachedRes.ExitCode -ne 0) {
                if (-not [string]::IsNullOrWhiteSpace($cachedRes.StdOut)) {
                    Write-Host $cachedRes.StdOut.TrimEnd() -ForegroundColor Red
                }
                if (-not [string]::IsNullOrWhiteSpace($cachedRes.StdErr)) {
                    Write-Host $cachedRes.StdErr.TrimEnd() -ForegroundColor Red
                }
                throw "git diff --cached --check failed with exit code $($cachedRes.ExitCode)."
            }

            Write-Host "  git diff --check (working tree & staged): clean" -ForegroundColor DarkGray

            # Also scan untracked source/build files (git diff --check only covers tracked files)
            $untrackedRes = Invoke-NativeCaptured -FilePath $gitCmd.Source -Arguments @("-c", "safe.directory=$gitSafeDir", "ls-files", "--others", "--exclude-standard", "--", "src", "build") -TimeoutSeconds 30
            if ($untrackedRes.ExitCode -ne 0) {
                throw "git ls-files (untracked) failed with exit code $($untrackedRes.ExitCode). StdErr: $($untrackedRes.StdErr)"
            }
            $untrackedExts = @('.cs', '.xaml', '.resx', '.ps1', '.csproj')
            $untrackedFiles = New-Object System.Collections.Generic.List[string]
            foreach ($relPath in ($untrackedRes.StdOut -split "`r?`n")) {
                $trimmed = $relPath.Trim()
                if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
                $ext = [System.IO.Path]::GetExtension($trimmed).ToLowerInvariant()
                if ($untrackedExts -contains $ext) {
                    $fullPath = Join-Path $root ($trimmed -replace '/', '\')
                    if (Test-Path -LiteralPath $fullPath) {
                        $untrackedFiles.Add($fullPath)
                    }
                }
            }
            if ($untrackedFiles.Count -gt 0) {
                $untrackedIssues = New-Object System.Collections.Generic.List[string]
                $trailingWsHits = @($untrackedFiles | Select-String -Pattern '[ \t]+$' -ErrorAction SilentlyContinue)
                foreach ($hit in $trailingWsHits) {
                    $untrackedIssues.Add(("{0}:{1}: trailing whitespace" -f $hit.Path, $hit.LineNumber))
                }
                $conflictHits = @($untrackedFiles | Select-String -Pattern '^(<<<<<<<|=======|>>>>>>>)( |$)' -ErrorAction SilentlyContinue)
                foreach ($hit in $conflictHits) {
                    $untrackedIssues.Add(("{0}:{1}: conflict marker: {2}" -f $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
                }
                if ($untrackedIssues.Count -gt 0) {
                    Write-Host "  Untracked file whitespace/conflict check failed:" -ForegroundColor Red
                    foreach ($issue in $untrackedIssues) {
                        Write-Host ("    {0}" -f $issue) -ForegroundColor Red
                    }
                    throw "Untracked file whitespace/conflict scan failed ($($untrackedIssues.Count) issue(s))."
                }
            }
            Write-Host ("  untracked src/build scan ({0} files): clean" -f $untrackedFiles.Count) -ForegroundColor DarkGray
            $details.Add(("git diff & {0} untracked clean" -f $untrackedFiles.Count))
        }

        # Store Policy 10.8.2 check (mirrors build/package.ps1)
        $forbiddenPattern = '(?i)(paypal|buymeacoffee|ko-fi|patreon)'
        $srcRoot = Join-Path $root "src"
        $srcFiles = Get-ChildItem -LiteralPath $srcRoot -Recurse -File | Where-Object {
            $_.FullName -notmatch '\\(bin|obj)\\' -and
            $_.Extension -in @('.cs', '.xaml', '.resx', '.json', '.xml', '.appxmanifest', '.csproj', '.md', '.txt')
        }
        $hits = @()
        if ($srcFiles) {
            $hits += $srcFiles | Select-String -Pattern $forbiddenPattern -ErrorAction SilentlyContinue
        }
        if ($hits.Count -gt 0) {
            Write-Host "  Store Policy 10.8.2 violation: forbidden payment keyword detected!" -ForegroundColor Red
            $hits | ForEach-Object { Write-Host ("    {0}:{1}: {2}" -f $_.Path, $_.LineNumber, $_.Line.Trim()) -ForegroundColor Red }
            throw "Store Policy 10.8.2 scan failed ($($hits.Count) hit(s))."
        }
        Write-Host "  Store Policy 10.8.2 source scan: 0 hits" -ForegroundColor DarkGray
        $details.Add("Policy 10.8.2: 0 hits")

        $ctx.Detail = ($details -join ", ")
    }

    # Step 2: Rust DSP tests + release build + Strict Debug build
    Invoke-GateStep -StepNumber 2 -TotalSteps $totalSteps -Title "Rust DSP + Strict Debug build (TreatWarningsAsErrors)" -Action {
        param($ctx)
        $rustCrate = Join-Path $root "native\soundbar_dsp"
        $cargoCmd = Get-Command cargo -ErrorAction SilentlyContinue
        $cargoExe = if ($cargoCmd) { $cargoCmd.Source } else { Join-Path $env:USERPROFILE ".cargo\bin\cargo.exe" }
        if (-not (Test-Path -LiteralPath $cargoExe)) {
            throw "cargo.exe not found on PATH or at '$cargoExe'."
        }
        Push-Location $rustCrate
        try {
            & $cargoExe test --release
            if ($LASTEXITCODE -ne 0) {
                throw "cargo test --release failed with exit code $LASTEXITCODE."
            }
            & $cargoExe build --release --target x86_64-pc-windows-msvc
            if ($LASTEXITCODE -ne 0) {
                throw "cargo build --release --target x86_64-pc-windows-msvc failed with exit code $LASTEXITCODE."
            }
        } finally {
            Pop-Location
        }
        & dotnet build $slnPath -c Debug -p:TreatWarningsAsErrors=true -nologo
        if ($LASTEXITCODE -ne 0) {
            throw "Debug build failed with exit code $LASTEXITCODE."
        }
        $ctx.Detail = "Rust DSP + Debug: 0 warnings, 0 errors"
    }

    # Step 3: Strict Release build
    Invoke-GateStep -StepNumber 3 -TotalSteps $totalSteps -Title "Strict Release build (TreatWarningsAsErrors)" -Action {
        param($ctx)
        & dotnet build $appProjPath -c Release -p:TreatWarningsAsErrors=true -nologo
        if ($LASTEXITCODE -ne 0) {
            throw "Release build failed with exit code $LASTEXITCODE."
        }
        $ctx.Detail = "0 warnings, 0 errors"
    }

    # Step 4: Automated test suite
    $testTitle = "Automated test suite"
    if (-not [string]::IsNullOrWhiteSpace($TestFilter)) {
        $testTitle = "Automated test suite (filter: $TestFilter)"
    }
    Invoke-GateStep -StepNumber 4 -TotalSteps $totalSteps -Title $testTitle -Skip:$SkipTests -SkipReason "-SkipTests specified" -Action {
        param($ctx)
        $testArgs = @("run", "--project", $testProjPath, "-c", "Debug", "--no-build")
        if (-not [string]::IsNullOrWhiteSpace($TestFilter)) {
            $testArgs += @("--", "--filter", $TestFilter)
        }
        & dotnet @testArgs
        if ($LASTEXITCODE -ne 0) {
            throw "Automated test suite failed with exit code $LASTEXITCODE."
        }
        if (-not [string]::IsNullOrWhiteSpace($TestFilter)) {
            $ctx.Detail = "filtered suite passed ($TestFilter)"
        } else {
            $ctx.Detail = "full suite passed"
        }
    }

    # Step 5: Release CLI & --smoke-test check
    Invoke-GateStep -StepNumber 5 -TotalSteps $totalSteps -Title "Release CLI & --smoke-test check" -Action {
        param($ctx)
        if (-not (Test-Path -LiteralPath $releaseExe)) {
            throw "Release executable not found at '$releaseExe'."
        }

        $tempConfigDir = Join-Path ([System.IO.Path]::GetTempPath()) ("qas-release-gate-" + [System.Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path $tempConfigDir | Out-Null
        try {
            $envOverrides = @{
                "QAS_TEST_CONFIG_DIRECTORY" = $tempConfigDir
                "QAS_TEST_LOG_PATH"         = (Join-Path $tempConfigDir "smoke-test.log")
            }

            # 5a: version
            $verRes = Invoke-NativeCaptured -FilePath $releaseExe -Arguments @("version") -EnvironmentOverrides $envOverrides -TimeoutSeconds $CliTimeoutSeconds
            if ($verRes.ExitCode -ne 0) {
                throw "'version' exited with code $($verRes.ExitCode). StdErr: $($verRes.StdErr)"
            }
            if (-not [string]::IsNullOrEmpty($verRes.StdErr)) {
                throw "'version' produced non-empty stderr: $($verRes.StdErr.Trim())"
            }
            $verLine = $verRes.StdOut.Trim()
            if ([string]::IsNullOrWhiteSpace($verLine) -or $verLine -notmatch 'SoundBar') {
                throw "'version' stdout did not contain expected banner. Got: '$verLine'"
            }
            Write-Host "  version     : OK ($verLine)" -ForegroundColor DarkGray

            # 5b: help
            $helpRes = Invoke-NativeCaptured -FilePath $releaseExe -Arguments @("help") -EnvironmentOverrides $envOverrides -TimeoutSeconds $CliTimeoutSeconds
            if ($helpRes.ExitCode -ne 0) {
                throw "'help' exited with code $($helpRes.ExitCode). StdErr: $($helpRes.StdErr)"
            }
            if (-not [string]::IsNullOrEmpty($helpRes.StdErr)) {
                throw "'help' produced non-empty stderr: $($helpRes.StdErr.Trim())"
            }
            if ([string]::IsNullOrWhiteSpace($helpRes.StdOut)) {
                throw "'help' produced empty stdout."
            }
            $helpLines = ($helpRes.StdOut -split "`r?`n" | Where-Object { $_ -ne "" }).Count
            Write-Host "  help        : OK ($helpLines non-empty lines, empty stderr)" -ForegroundColor DarkGray

            # 5c: --smoke-test
            $smokeWatch = [System.Diagnostics.Stopwatch]::StartNew()
            $smokeRes = Invoke-NativeCaptured -FilePath $releaseExe -Arguments @("--smoke-test") -EnvironmentOverrides $envOverrides -TimeoutSeconds $CliTimeoutSeconds
            $smokeWatch.Stop()
            if ($smokeRes.ExitCode -ne 0) {
                $smokeLogPath = Join-Path $tempConfigDir "smoke-test.log"
                $logTail = ""
                if (Test-Path -LiteralPath $smokeLogPath) {
                    $logTail = "`n--- smoke-test.log ---`n" + (Get-Content -LiteralPath $smokeLogPath -Raw)
                }
                throw "'--smoke-test' exited with code $($smokeRes.ExitCode). StdErr: $($smokeRes.StdErr)$logTail"
            }
            if (-not [string]::IsNullOrEmpty($smokeRes.StdErr)) {
                throw "'--smoke-test' produced non-empty stderr: $($smokeRes.StdErr.Trim())"
            }
            Write-Host ("  --smoke-test: OK ({0:N0} ms, exit 0, empty stderr)" -f $smokeWatch.Elapsed.TotalMilliseconds) -ForegroundColor DarkGray

            $ctx.Detail = "version, help, --smoke-test passed (exit 0, empty stderr)"
        } finally {
            Remove-Item -LiteralPath $tempConfigDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # Step 6: Opt-in MSIX Packaging & < 66 MiB size budget check
    Invoke-GateStep -StepNumber 6 -TotalSteps $totalSteps -Title "MSIX packaging & < $SizeBudgetMiB MiB budget check" -Skip:(-not $Package) -SkipReason "Opt-in (-Package not specified)" -Action {
        param($ctx)
        if (-not (Test-Path -LiteralPath $packageScript)) {
            throw "Packaging script not found at '$packageScript'."
        }

        $pkgParams = @{
            Mode          = $PackageMode
            SizeBudgetMiB = $SizeBudgetMiB
            Configuration = "Release"
        }
        if ($PackageMode -eq "Sideload") {
            $pkgParams["CertThumbprint"] = $CertThumbprint
        }

        $global:LASTEXITCODE = 0
        & $packageScript @pkgParams
        if ($LASTEXITCODE -ne 0) {
            throw "build/package.ps1 exited with code $LASTEXITCODE."
        }

        $pkgVersion = Get-QasPackageVersion -PropsFile $propsPath
        if ($PackageMode -eq "Sideload") {
            $msixPath = Join-Path $artifactsDir ("QuickAudioSwitcher_{0}_x64_SIDELOAD_DO_NOT_SUBMIT.msix" -f $pkgVersion)
        } else {
            $msixPath = Join-Path $artifactsDir ("QuickAudioSwitcher_{0}_x64.msix" -f $pkgVersion)
        }

        if (-not (Test-Path -LiteralPath $msixPath)) {
            throw "Expected MSIX artifact not found at '$msixPath'."
        }

        $msixInfo  = Get-Item -LiteralPath $msixPath
        $sizeBytes = $msixInfo.Length
        $sizeMiB   = [math]::Round($sizeBytes / 1MB, 2)
        $budgetBytes = [int64][math]::Floor($SizeBudgetMiB * 1MB)

        if ($sizeBytes -ge $budgetBytes) {
            throw "MSIX size $sizeMiB MiB ($sizeBytes bytes) is not under the < $SizeBudgetMiB MiB budget ($msixPath)."
        }

        Write-Host ("  Verified MSIX: {0} ({1:N2} MiB < {2} MiB)" -f $msixPath, $sizeMiB, $SizeBudgetMiB) -ForegroundColor DarkGray
        $ctx.Detail = ("{0} ({1:N2} MiB < {2} MiB)" -f (Split-Path -Leaf $msixPath), $sizeMiB, $SizeBudgetMiB)
    }

    $gateSucceeded = $true
} catch {
    $gateSucceeded = $false
} finally {
    Pop-Location
}

Write-GateSummary -Succeeded $gateSucceeded
if ($gateSucceeded) {
    exit 0
}
exit 1
