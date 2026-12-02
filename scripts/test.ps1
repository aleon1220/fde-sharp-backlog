[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$Restore,
    [switch]$Help,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = (Resolve-Path (Join-Path $ScriptDir "..")).Path
$SolutionPath = Join-Path $RepoRoot "SmartBacklogAssistant.slnx"

if ($Help) {
    @"
Usage: .\scripts\test.ps1 [OPTIONS]

Runs the SmartBacklogAssistant test suite with TRX reporting and prints
every test case title alongside its PASS / FAIL status and duration.

Parameters:
  -Configuration <Debug|Release>  Build configuration (default: Release)
  -Restore                        Run dotnet restore --locked-mode first
  -Help                           Show this help message
"@ | Write-Host
    exit 0
}

function Resolve-DotNetExecutable {
    $cmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    if ($env:USERPROFILE) {
        $candidate = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
        if (Test-Path $candidate) { return $candidate }
    }
    throw ".NET 10 SDK not found on PATH or under $env:USERPROFILE\.dotnet."
}

$dotnetBin = Resolve-DotNetExecutable
if ([string]::IsNullOrWhiteSpace($env:DOTNET_CLI_TELEMETRY_OPTOUT)) { $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1" }

if ($Restore) {
    $restoreScript = Join-Path $ScriptDir "restore-nuget.ps1"
    if (Test-Path $restoreScript) {
        & $restoreScript -LockedMode
    }
    else {
        & $dotnetBin restore $SolutionPath --locked-mode
    }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$resultsDir = Join-Path ([System.IO.Path]::GetTempPath()) ("sba-test-results-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $resultsDir | Out-Null

try {
    $trxFile = Join-Path $resultsDir "results.trx"
    Write-Host "Running SmartBacklogAssistant test suite ($Configuration)..."

    $dotnetArgs = @(
        "test", $SolutionPath,
        "-c", $Configuration,
        "--no-restore",
        "--results-directory", $resultsDir,
        "--logger", "trx;LogFileName=results.trx",
        "--verbosity", "minimal"
    )
    if ($ExtraArgs) {
        $dotnetArgs += $ExtraArgs
    }

    & $dotnetBin @dotnetArgs
    $testExit = $LASTEXITCODE

    if (-not (Test-Path $trxFile)) {
        throw "Expected TRX test report at '$trxFile' was not generated."
    }

    [xml]$trx = Get-Content -Path $trxFile -Raw
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $nsUri = $trx.DocumentElement.NamespaceURI
    if (-not [string]::IsNullOrWhiteSpace($nsUri)) {
        $ns.AddNamespace("t", $nsUri)
        $resultNodes = $trx.SelectNodes("//t:UnitTestResult", $ns)
    }
    else {
        $resultNodes = $trx.SelectNodes("//UnitTestResult")
    }

    Write-Host ""
    Write-Host "==================== Test Results (Per-Test Breakdown) ===================="

    $passed = 0
    $failed = 0
    $skipped = 0
    $rows = @()

    foreach ($node in $resultNodes) {
        $rawName = [string]$node.GetAttribute("testName")
        $outcome = [string]$node.GetAttribute("outcome")
        $durationText = [string]$node.GetAttribute("duration")

        $parenIdx = $rawName.IndexOf('(')
        $prefix = if ($parenIdx -ge 0) { $rawName.Substring(0, $parenIdx) } else { $rawName }
        $suffix = if ($parenIdx -ge 0) { $rawName.Substring($parenIdx) } else { "" }
        $dotSegments = $prefix.Split('.')
        $shortPrefix = if ($dotSegments.Length -ge 2) {
            "$($dotSegments[$dotSegments.Length - 2]).$($dotSegments[$dotSegments.Length - 1])"
        }
        else {
            $prefix
        }
        $displayTitle = $shortPrefix.Replace('_', ' ') + $suffix

        $durationSuffix = ""
        $parsedTs = [TimeSpan]::Zero
        if (-not [string]::IsNullOrWhiteSpace($durationText) -and [TimeSpan]::TryParse($durationText, [ref]$parsedTs)) {
            $totalMs = $parsedTs.TotalMilliseconds
            $durationSuffix = if ($totalMs -lt 1000) { " ($([Math]::Round($totalMs)) ms)" } else { " ($([Math]::Round($totalMs / 1000.0, 2)) s)" }
        }

        if ($outcome -ieq "Passed") {
            $passed++
            $rows += [pscustomobject]@{ SortKey = $displayTitle; Badge = "[PASS]"; Color = "Green"; Title = $displayTitle; Duration = $durationSuffix }
        }
        elseif ($outcome -ieq "Failed") {
            $failed++
            $rows += [pscustomobject]@{ SortKey = $displayTitle; Badge = "[FAIL]"; Color = "Red"; Title = $displayTitle; Duration = $durationSuffix }
        }
        else {
            $skipped++
            $rows += [pscustomobject]@{ SortKey = $displayTitle; Badge = "[SKIP]"; Color = "Yellow"; Title = $displayTitle; Duration = $durationSuffix }
        }
    }

    foreach ($row in ($rows | Sort-Object SortKey)) {
        Write-Host -NoNewline "  "
        Write-Host -NoNewline $row.Badge -ForegroundColor $row.Color
        Write-Host -NoNewline " $($row.Title)"
        Write-Host $row.Duration -ForegroundColor DarkGray
    }

    $total = $passed + $failed + $skipped
    Write-Host "==========================================================================="
    $summaryColor = if ($failed -eq 0) { "Green" } else { "Red" }
    Write-Host "  Summary: Passed: $passed, Failed: $failed, Skipped: $skipped, Total: $total" -ForegroundColor $summaryColor
    Write-Host "==========================================================================="

    exit $testExit
}
finally {
    if (Test-Path $resultsDir) {
        Remove-Item -Path $resultsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
