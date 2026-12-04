[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [ValidateSet("hybrid", "layer", "class", "domain")]
    [string]$GroupBy = "hybrid",
    [switch]$Details,
    [ValidateRange(0, 1000)]
    [int]$TopSlowest = 5,
    [string]$MarkdownPath = "",
    [switch]$NoStepSummary,
    [string]$TrxFile = "",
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

Runs the SmartBacklogAssistant test suite with TRX reporting and prints a
grouped test summary (Layer -> Class by default), failure details, and slowest tests.

Parameters:
  -Configuration <Debug|Release>         Build configuration (default: Release)
  -GroupBy <hybrid|layer|class|domain>   Grouping mode (default: hybrid)
  -Details                               Include full per-test breakdown grouped under headers (also supports -Verbose)
  -TopSlowest <int>                      Number of slowest tests to highlight (default: 5, 0=off)
  -MarkdownPath <string>                 Write a Markdown grouped summary report to path
  -NoStepSummary                         Do not append Markdown summary to GITHUB_STEP_SUMMARY
  -TrxFile <string>                      Render grouped summary from an existing .trx file
  -Restore                               Run dotnet restore --locked-mode first
  -Help                                  Show this help message
"@ | Write-Host
    exit 0
}

$NormalizedGroupBy = $GroupBy.ToLowerInvariant()
$IsVerbose = $Details.IsPresent -or $PSBoundParameters.ContainsKey("Verbose")

function Resolve-DotNetExecutable {
    $cmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    if ($env:USERPROFILE) {
        $candidate = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
        if (Test-Path $candidate) { return $candidate }
    }
    throw ".NET 10 SDK not found on PATH or under $env:USERPROFILE\.dotnet."
}

$DomainMap = @{
    "AiModelOrchestratorTests" = "AI Providers & Models"
    "AiProviderOrchestratorTests" = "AI Providers & Models"
    "ApiKeyManagementServiceTests" = "AI Providers & Models"
    "GeminiApiClientTests" = "AI Providers & Models"
    "GeminiSecretProviderTests" = "AI Providers & Models"
    "ModelCatalogServiceTests" = "AI Providers & Models"
    "OpenAiGatewayClientTests" = "AI Providers & Models"
    "CliArgumentParserTests" = "Interactive CLI & TUI"
    "CliMenuRunnerTests" = "Interactive CLI & TUI"
    "CliSubcommandTests" = "Interactive CLI & TUI"
    "ClipboardServiceTests" = "Interactive CLI & TUI"
    "ConsoleColorWriterTests" = "Interactive CLI & TUI"
    "RuntimeEnvironmentServiceTests" = "Interactive CLI & TUI"
    "AsIsV1WorkflowTests" = "Workflow & Formatting"
    "DescriptionFormatterTests" = "Workflow & Formatting"
    "GoalExpansionSynthesizerTests" = "Workflow & Formatting"
    "JiraBacklogFormatterTests" = "Workflow & Formatting"
    "MarkdownOutcomeRendererTests" = "Workflow & Formatting"
    "PromptTemplateServiceTests" = "Workflow & Formatting"
    "RawDataCollectorTests" = "Workflow & Formatting"
    "CliLoggingTests" = "Workspace & Telemetry"
    "CliSettingsServiceTests" = "Workspace & Telemetry"
    "WorkspacePathServiceTests" = "Workspace & Telemetry"
    "GitHubProjectSyncContractTests" = "Release & Contracts"
    "NuGetHardeningContractTests" = "Release & Contracts"
    "ReleaseBinaryContractTests" = "Release & Contracts"
    "Tweaks15MilestoneTests" = "Release & Contracts"
}

$LayerOrder = @{ "Unit" = 0; "Contract" = 1; "Integration" = 2 }
$DomainOrder = @{
    "AI Providers & Models" = 0
    "Interactive CLI & TUI" = 1
    "Workflow & Formatting" = 2
    "Workspace & Telemetry" = 3
    "Release & Contracts" = 4
    "End-to-End Integration" = 5
    "Additional Suites" = 6
}

function Resolve-TestLayer([string]$fullClass, [string]$shortClass) {
    $lower = $fullClass.ToLowerInvariant()
    if ($lower.Contains(".integration.") -or $lower.EndsWith(".integration")) {
        return "Integration"
    }
    if ($shortClass.EndsWith("ContractTests")) {
        return "Contract"
    }
    return "Unit"
}

function Resolve-TestDomain([string]$shortClass, [string]$layer) {
    if ($DomainMap.ContainsKey($shortClass)) {
        return $DomainMap[$shortClass]
    }
    $lower = $shortClass.ToLowerInvariant()
    if ($layer -eq "Contract" -or $lower.Contains("contract")) { return "Release & Contracts" }
    if ($lower -match "gemini|openai|grok|ai|model|apikey") { return "AI Providers & Models" }
    if ($lower -match "cli|menu|subcommand|clipboard|color|runtime") { return "Interactive CLI & TUI" }
    if ($lower -match "workspace|setting|logging") { return "Workspace & Telemetry" }
    if ($lower -match "workflow|formatter|renderer|prompt|synthesizer|collector") { return "Workflow & Formatting" }
    if ($layer -eq "Integration") { return "End-to-End Integration" }
    return "Additional Suites"
}

function Format-DurationMs([double]$totalMs) {
    if ($totalMs -lt 1000.0) {
        return "$([Math]::Round($totalMs)) ms"
    }
    return "$([Math]::Round($totalMs / 1000.0, 2).ToString('0.00', [System.Globalization.CultureInfo]::InvariantCulture)) s"
}

function Get-GroupStatus([int]$p, [int]$f, [int]$s) {
    if ($f -gt 0) { return @{ Badge = "[FAIL]"; Word = "FAIL"; Color = "Red" } }
    if ($p -eq 0 -and $s -gt 0) { return @{ Badge = "[SKIP]"; Word = "SKIP"; Color = "Yellow" } }
    return @{ Badge = "[PASS]"; Word = "PASS"; Color = "Green" }
}

function Aggregate-Records($items) {
    $arr = @($items)
    $p = @($arr | Where-Object { $_.Status -eq "passed" }).Count
    $f = @($arr | Where-Object { $_.Status -eq "failed" }).Count
    $s = @($arr | Where-Object { $_.Status -eq "skipped" }).Count
    $dur = 0.0
    foreach ($item in $arr) { $dur += $item.DurationMs }
    return [pscustomobject]@{
        Passed = $p
        Failed = $f
        Skipped = $s
        Total = $arr.Count
        DurationMs = $dur
    }
}

function Render-GroupTable([int]$labelWidth, [string]$title, $rowsData, $subtotal = $null, [string]$subtotalLabel = "") {
    Write-Host ""
    Write-Host "  $title" -ForegroundColor Cyan
    $header = ("  {0,-$labelWidth}  {1,-6}  {2,5}  {3,5}  {4,5}  {5,5}  {6,9}" -f "Suite / Group", "Status", "Pass", "Fail", "Skip", "Total", "Duration")
    $sep = ("  {0}  ------  -----  -----  -----  -----  ---------" -f ("-" * $labelWidth))
    Write-Host $header
    Write-Host $sep -ForegroundColor DarkGray
    foreach ($entry in $rowsData) {
        $name = [string]$entry.Name
        $st = $entry.Stats
        $meta = Get-GroupStatus $st.Passed $st.Failed $st.Skipped
        $shownName = if ($name.Length -le ($labelWidth - 7)) { $name } else { $name.Substring(0, $labelWidth - 10) + "..." }
        Write-Host -NoNewline "  "
        Write-Host -NoNewline $meta.Badge -ForegroundColor $meta.Color
        Write-Host -NoNewline (" {0,-$($labelWidth - 7)}  " -f $shownName)
        Write-Host -NoNewline ("{0,-6}  " -f $meta.Word) -ForegroundColor $meta.Color
        Write-Host -NoNewline ("{0,5}  " -f $st.Passed) -ForegroundColor Green
        Write-Host -NoNewline ("{0,5}  " -f $st.Failed) -ForegroundColor $(if ($st.Failed -gt 0) { "Red" } else { "DarkGray" })
        Write-Host -NoNewline ("{0,5}  " -f $st.Skipped) -ForegroundColor $(if ($st.Skipped -gt 0) { "Yellow" } else { "DarkGray" })
        Write-Host -NoNewline ("{0,5}  " -f $st.Total)
        Write-Host ("{0,9}" -f (Format-DurationMs $st.DurationMs)) -ForegroundColor DarkGray
    }
    if ($null -ne $subtotal) {
        $subMeta = Get-GroupStatus $subtotal.Passed $subtotal.Failed $subtotal.Skipped
        $subLabel = if ([string]::IsNullOrWhiteSpace($subtotalLabel)) { "Subtotal ($title)" } else { $subtotalLabel }
        $shownSub = if ($subLabel.Length -le $labelWidth) { $subLabel } else { $subLabel.Substring(0, $labelWidth - 3) + "..." }
        Write-Host $sep -ForegroundColor DarkGray
        Write-Host -NoNewline ("  {0,-$labelWidth}  " -f $shownSub)
        Write-Host -NoNewline ("{0,-6}  " -f $subMeta.Word) -ForegroundColor $subMeta.Color
        Write-Host ("{0,5}  {1,5}  {2,5}  {3,5}  {4,9}" -f $subtotal.Passed, $subtotal.Failed, $subtotal.Skipped, $subtotal.Total, (Format-DurationMs $subtotal.DurationMs))
    }
}

$resultsDir = $null
$testExit = 0
$effectiveTrx = $TrxFile

try {
    if (-not [string]::IsNullOrWhiteSpace($effectiveTrx)) {
        if (-not (Test-Path $effectiveTrx)) {
            throw "Specified -TrxFile '$effectiveTrx' was not found."
        }
    }
    else {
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
        $effectiveTrx = Join-Path $resultsDir "results.trx"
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
    }

    if (-not (Test-Path $effectiveTrx)) {
        throw "Expected TRX test report at '$effectiveTrx' was not generated."
    }

    [xml]$trx = Get-Content -Path $effectiveTrx -Raw
    $ns = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $nsUri = $trx.DocumentElement.NamespaceURI
    if (-not [string]::IsNullOrWhiteSpace($nsUri)) {
        $ns.AddNamespace("t", $nsUri)
        $unitTestNodes = $trx.SelectNodes("//t:UnitTest", $ns)
        $resultNodes = $trx.SelectNodes("//t:UnitTestResult", $ns)
    }
    else {
        $unitTestNodes = $trx.SelectNodes("//UnitTest")
        $resultNodes = $trx.SelectNodes("//UnitTestResult")
    }

    $unitTestClassMap = @{}
    foreach ($ut in $unitTestNodes) {
        $uid = [string]$ut.GetAttribute("id")
        $tm = if (-not [string]::IsNullOrWhiteSpace($nsUri)) { $ut.SelectSingleNode("t:TestMethod", $ns) } else { $ut.SelectSingleNode("TestMethod") }
        $className = if ($null -ne $tm) { [string]$tm.GetAttribute("className") } else { "" }
        if (-not [string]::IsNullOrWhiteSpace($uid)) {
            $unitTestClassMap[$uid] = $className
        }
    }

    $records = New-Object System.Collections.Generic.List[object]
    $totalPassed = 0
    $totalFailed = 0
    $totalSkipped = 0
    $totalMs = 0.0

    foreach ($node in $resultNodes) {
        $rawName = [string]$node.GetAttribute("testName")
        $testId = [string]$node.GetAttribute("testId")
        $outcome = [string]$node.GetAttribute("outcome")
        $durationText = [string]$node.GetAttribute("duration")

        $durMs = 0.0
        $parsedTs = [TimeSpan]::Zero
        if (-not [string]::IsNullOrWhiteSpace($durationText) -and [TimeSpan]::TryParse($durationText, [ref]$parsedTs)) {
            $durMs = $parsedTs.TotalMilliseconds
        }
        $totalMs += $durMs

        $trxClass = if ($unitTestClassMap.ContainsKey($testId)) { $unitTestClassMap[$testId] } else { "" }
        $fullClass = if (-not [string]::IsNullOrWhiteSpace($trxClass)) { ($trxClass -split ",")[0].Trim() } else { "" }
        if ([string]::IsNullOrWhiteSpace($fullClass)) {
            $prefixRaw = ($rawName -split "\(", 2)[0]
            if ($prefixRaw.Contains(".")) {
                $fullClass = $prefixRaw.Substring(0, $prefixRaw.LastIndexOf("."))
            }
        }
        $shortClass = if (-not [string]::IsNullOrWhiteSpace($fullClass)) { $fullClass.Substring($fullClass.LastIndexOf(".") + 1) } else { "UnknownSuite" }
        $layer = Resolve-TestLayer $fullClass $shortClass
        $domain = Resolve-TestDomain $shortClass $layer

        $parenIdx = $rawName.IndexOf("(")
        $prefix = if ($parenIdx -ge 0) { $rawName.Substring(0, $parenIdx) } else { $rawName }
        $suffix = if ($parenIdx -ge 0) { $rawName.Substring($parenIdx) } else { "" }
        $dotSegments = $prefix.Split(".")
        $shortPrefix = if ($dotSegments.Length -ge 2) { "$($dotSegments[$dotSegments.Length - 2]).$($dotSegments[$dotSegments.Length - 1])" } else { "$shortClass.$prefix" }
        $displayTitle = $shortPrefix.Replace("_", " ") + $suffix

        $errorMsg = ""
        if ($outcome -ieq "Passed") {
            $status = "passed"; $badge = "[PASS]"; $color = "Green"; $totalPassed++
        }
        elseif ($outcome -ieq "Failed") {
            $status = "failed"; $badge = "[FAIL]"; $color = "Red"; $totalFailed++
            $errNode = if (-not [string]::IsNullOrWhiteSpace($nsUri)) { $node.SelectSingleNode(".//t:ErrorInfo/t:Message", $ns) } else { $node.SelectSingleNode(".//ErrorInfo/Message") }
            if ($null -ne $errNode -and -not [string]::IsNullOrWhiteSpace($errNode.InnerText)) {
                $lines = @($errNode.InnerText -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                if ($lines.Count -gt 0) {
                    $joined = ($lines | Select-Object -First 2) -join " | "
                    $errorMsg = if ($joined.Length -le 180) { $joined } else { $joined.Substring(0, 177) + "..." }
                }
            }
        }
        else {
            $status = "skipped"; $badge = "[SKIP]"; $color = "Yellow"; $totalSkipped++
        }

        $records.Add([pscustomobject]@{
            RawName = $rawName
            DisplayName = $displayTitle
            FullClass = $fullClass
            ShortClass = $shortClass
            Layer = $layer
            Domain = $domain
            Status = $status
            Badge = $badge
            Color = $color
            DurationMs = $durMs
            ErrorMsg = $errorMsg
        })
    }

    $totalTests = $records.Count
    $totalSuites = @($records | Select-Object -ExpandProperty ShortClass -Unique).Count
    $modeLabel = switch ($NormalizedGroupBy) {
        "hybrid" { "Layer -> Class" }
        "layer" { "Layer" }
        "class" { "Class" }
        "domain" { "Functional Domain" }
    }

    Write-Host ""
    Write-Host "===================================================================================="
    Write-Host "  Test Report — Grouped Summary ($modeLabel)"
    Write-Host "===================================================================================="

    $mdLines = New-Object System.Collections.Generic.List[string]
    $mdLines.Add("## SmartBacklogAssistant Test Report ($Configuration)")
    $mdLines.Add("")
    $mdLines.Add("- **Outcome:** $(if ($totalFailed -eq 0) { 'PASSED' } else { 'FAILED' }) | **Passed:** $totalPassed | **Failed:** $totalFailed | **Skipped:** $totalSkipped | **Total:** $totalTests | **Suites:** $totalSuites | **Duration:** $(Format-DurationMs $totalMs) | **Grouping:** ``$NormalizedGroupBy``")
    $mdLines.Add("")

    $labelMax = 34
    foreach ($r in $records) {
        $cand = $r.ShortClass.Length + 7
        if ($cand -gt $labelMax) { $labelMax = $cand }
    }
    $labelWidth = [Math]::Min($labelMax, 46)

    if ($NormalizedGroupBy -eq "hybrid") {
        $mdLines.Add("| Layer | Suite | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---|---:|---:|---:|---:|---:|")
        $layers = @($records | Group-Object Layer | Sort-Object { if ($LayerOrder.ContainsKey($_.Name)) { $LayerOrder[$_.Name] } else { 99 } }, Name)
        foreach ($layerGroup in $layers) {
            $classGroups = @($layerGroup.Group | Group-Object ShortClass | Sort-Object { if (@($_.Group | Where-Object { $_.Status -eq 'failed' }).Count -gt 0) { 0 } else { 1 } }, { $_.Name.ToLowerInvariant() })
            $classRows = @()
            foreach ($cg in $classGroups) {
                $st = Aggregate-Records $cg.Group
                $classRows += [pscustomobject]@{ Name = $cg.Name; Stats = $st }
                $meta = Get-GroupStatus $st.Passed $st.Failed $st.Skipped
                $mdLines.Add("| $($layerGroup.Name) | ``$($cg.Name)`` | $($meta.Word) | $($st.Passed) | $($st.Failed) | $($st.Skipped) | $($st.Total) | $(Format-DurationMs $st.DurationMs) |")
            }
            $layerStats = Aggregate-Records $layerGroup.Group
            Render-GroupTable $labelWidth "[$($layerGroup.Name)] ($($classGroups.Count) suites)" $classRows $layerStats "Subtotal ($($layerGroup.Name))"
            $subMeta = Get-GroupStatus $layerStats.Passed $layerStats.Failed $layerStats.Skipped
            $mdLines.Add("| **$($layerGroup.Name) Subtotal** | **$($classGroups.Count) suites** | **$($subMeta.Word)** | **$($layerStats.Passed)** | **$($layerStats.Failed)** | **$($layerStats.Skipped)** | **$($layerStats.Total)** | **$(Format-DurationMs $layerStats.DurationMs)** |")
        }
    }
    elseif ($NormalizedGroupBy -eq "layer") {
        $mdLines.Add("| Layer | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $rowsData = @()
        $layers = @($records | Group-Object Layer | Sort-Object { if ($LayerOrder.ContainsKey($_.Name)) { $LayerOrder[$_.Name] } else { 99 } }, Name)
        foreach ($lg in $layers) {
            $st = Aggregate-Records $lg.Group
            $rowsData += [pscustomobject]@{ Name = $lg.Name; Stats = $st }
            $meta = Get-GroupStatus $st.Passed $st.Failed $st.Skipped
            $mdLines.Add("| $($lg.Name) | $($meta.Word) | $($st.Passed) | $($st.Failed) | $($st.Skipped) | $($st.Total) | $(Format-DurationMs $st.DurationMs) |")
        }
        Render-GroupTable $labelWidth "[Layers]" $rowsData $null
    }
    elseif ($NormalizedGroupBy -eq "class") {
        $mdLines.Add("| Suite | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $rowsData = @()
        $classes = @($records | Group-Object ShortClass | Sort-Object { if (@($_.Group | Where-Object { $_.Status -eq 'failed' }).Count -gt 0) { 0 } else { 1 } }, { $_.Name.ToLowerInvariant() })
        foreach ($cg in $classes) {
            $st = Aggregate-Records $cg.Group
            $rowsData += [pscustomobject]@{ Name = $cg.Name; Stats = $st }
            $meta = Get-GroupStatus $st.Passed $st.Failed $st.Skipped
            $mdLines.Add("| ``$($cg.Name)`` | $($meta.Word) | $($st.Passed) | $($st.Failed) | $($st.Skipped) | $($st.Total) | $(Format-DurationMs $st.DurationMs) |")
        }
        Render-GroupTable $labelWidth "[Test Classes] ($($classes.Count) suites)" $rowsData $null
    }
    elseif ($NormalizedGroupBy -eq "domain") {
        $mdLines.Add("| Domain | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $rowsData = @()
        $domains = @($records | Group-Object Domain | Sort-Object { if (@($_.Group | Where-Object { $_.Status -eq 'failed' }).Count -gt 0) { 0 } else { 1 } }, { if ($DomainOrder.ContainsKey($_.Name)) { $DomainOrder[$_.Name] } else { 99 } }, Name)
        foreach ($dg in $domains) {
            $st = Aggregate-Records $dg.Group
            $rowsData += [pscustomobject]@{ Name = $dg.Name; Stats = $st }
            $meta = Get-GroupStatus $st.Passed $st.Failed $st.Skipped
            $mdLines.Add("| $($dg.Name) | $($meta.Word) | $($st.Passed) | $($st.Failed) | $($st.Skipped) | $($st.Total) | $(Format-DurationMs $st.DurationMs) |")
        }
        Render-GroupTable $labelWidth "[Functional Domains] ($($domains.Count) domains)" $rowsData $null
    }

    if ($IsVerbose) {
        Write-Host ""
        Write-Host "-------------------- Test Results (Grouped Per-Test Breakdown) --------------------"
        $grouped = $records | Group-Object {
            if ($NormalizedGroupBy -eq "domain") { $_.Domain }
            elseif ($NormalizedGroupBy -eq "layer") { $_.Layer }
            else { "[$($_.Layer)] $($_.ShortClass)" }
        } | Sort-Object Name

        $mdLines.Add("")
        $mdLines.Add("<details>")
        $mdLines.Add("<summary>Per-Test Breakdown ($totalTests tests)</summary>")
        $mdLines.Add("")
        foreach ($g in $grouped) {
            Write-Host ""
            Write-Host "  $($g.Name) ($($g.Count) tests)"
            $mdLines.Add("#### $($g.Name) ($($g.Count) tests)")
            $items = @($g.Group | Sort-Object { if ($_.Status -eq "failed") { 0 } else { 1 } }, { $_.DisplayName.ToLowerInvariant() })
            foreach ($item in $items) {
                $dur = Format-DurationMs $item.DurationMs
                Write-Host -NoNewline "    "
                Write-Host -NoNewline $item.Badge -ForegroundColor $item.Color
                Write-Host -NoNewline " $($item.DisplayName) "
                Write-Host "($dur)" -ForegroundColor DarkGray
                $mdLines.Add("- ``$($item.Badge)`` $($item.DisplayName) ($dur)")
            }
        }
        $mdLines.Add("")
        $mdLines.Add("</details>")
    }

    $failedItems = @($records | Where-Object { $_.Status -eq "failed" })
    if ($failedItems.Count -gt 0) {
        Write-Host ""
        Write-Host "  Failed Tests ($($failedItems.Count)):" -ForegroundColor Red
        $mdLines.Add("")
        $mdLines.Add("### Failed Tests ($($failedItems.Count))")
        $mdLines.Add("")
        foreach ($item in $failedItems) {
            $dur = Format-DurationMs $item.DurationMs
            Write-Host -NoNewline "    "
            Write-Host -NoNewline "[FAIL]" -ForegroundColor Red
            Write-Host -NoNewline " $($item.DisplayName) "
            Write-Host "($dur)" -ForegroundColor DarkGray
            if (-not [string]::IsNullOrWhiteSpace($item.ErrorMsg)) {
                Write-Host "           Reason: $($item.ErrorMsg)" -ForegroundColor DarkGray
                $mdLines.Add("- ``$($item.DisplayName)`` ($dur) — ``$($item.ErrorMsg)``")
            }
            else {
                $mdLines.Add("- ``$($item.DisplayName)`` ($dur)")
            }
        }
    }

    if ($TopSlowest -gt 0 -and $totalTests -gt 0) {
        $slowest = @($records | Sort-Object @{ Expression = "DurationMs"; Descending = $true }, @{ Expression = "DisplayName"; Descending = $false } | Select-Object -First $TopSlowest)
        Write-Host ""
        Write-Host "  Slowest Tests (Top $($slowest.Count)):"
        $mdLines.Add("")
        $mdLines.Add("### Slowest Tests (Top $($slowest.Count))")
        $mdLines.Add("")
        $mdLines.Add("| # | Test | Layer | Duration |")
        $mdLines.Add("|---:|---|---|---:|")
        $rank = 1
        foreach ($item in $slowest) {
            $dur = Format-DurationMs $item.DurationMs
            Write-Host -NoNewline "    $rank. "
            Write-Host -NoNewline $item.Badge -ForegroundColor $item.Color
            Write-Host -NoNewline " $($item.DisplayName) "
            Write-Host "($dur)" -ForegroundColor DarkGray
            $mdLines.Add("| $rank | ``$($item.DisplayName)`` | $($item.Layer) | $dur |")
            $rank++
        }
    }

    Write-Host ""
    Write-Host "===================================================================================="
    $summaryColor = if ($totalFailed -eq 0) { "Green" } else { "Red" }
    Write-Host "  Summary: Passed: $totalPassed, Failed: $totalFailed, Skipped: $totalSkipped, Total: $totalTests | Suites: $totalSuites | Duration: $(Format-DurationMs $totalMs)" -ForegroundColor $summaryColor
    if (-not $IsVerbose) {
        Write-Host "  View: -GroupBy $NormalizedGroupBy (options: hybrid, layer, class, domain) | Run with -Details for per-test lines" -ForegroundColor DarkGray
    }
    else {
        Write-Host "  View: -GroupBy $NormalizedGroupBy -Details" -ForegroundColor DarkGray
    }
    Write-Host "===================================================================================="

    $markdownContent = ($mdLines -join "`n") + "`n"
    if (-not [string]::IsNullOrWhiteSpace($MarkdownPath)) {
        $parent = Split-Path -Parent $MarkdownPath
        if (-not [string]::IsNullOrWhiteSpace($parent)) {
            New-Item -ItemType Directory -Force -Path $parent | Out-Null
        }
        Set-Content -Path $MarkdownPath -Value $markdownContent -Encoding UTF8
    }
    if (-not $NoStepSummary -and -not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
        Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value $markdownContent -Encoding UTF8
    }

    if ($testExit -eq 0 -and $totalFailed -gt 0) {
        $testExit = 1
    }
    exit $testExit
}
finally {
    if ($null -ne $resultsDir -and (Test-Path $resultsDir)) {
        Remove-Item -Path $resultsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
