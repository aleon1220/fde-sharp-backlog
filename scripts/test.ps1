[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [ValidateSet("hybrid", "layer", "class", "domain")]
    [string]$GroupBy = "hybrid",
    [switch]$Details,
    [ValidateRange(0, 1000)]
    [int]$TopSlowest = 5,
    [string]$Filter = "",
    [switch]$NoBuild,
    [string]$MarkdownPath = "",
    [switch]$NoStepSummary,
    [string]$TrxFile = "",
    [switch]$Restore,
    [switch]$Help,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ExtraArgs = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $ScriptDir "..")).Path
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
  -Filter <string>                       Pass --filter <string> to dotnet test
  -NoBuild                               Pass --no-build to dotnet test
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

$isRedirected = $false
try {
    $isRedirected = [Console]::IsOutputRedirected
}
catch {
    $isRedirected = $true
}
$UseColor = (-not $isRedirected -or $env:GITHUB_ACTIONS -eq "true" -or $env:FORCE_COLOR -eq "1") -and [string]::IsNullOrEmpty($env:NO_COLOR) -and ($env:TERM -ne "dumb")
$IconOk = [char]::ConvertFromUtf32(0x2705)
$IconWarn = [char]::ConvertFromUtf32(0x26A0)
$IconFail = [char]::ConvertFromUtf32(0x274C)
$PlainBuffer = if ($UseColor) { $null } else { New-Object System.Text.StringBuilder 8192 }

function Write-ReportLine {
    param(
        [string]$Text = "",
        [string]$Color = ""
    )
    if ($null -ne $PlainBuffer) {
        [void]$PlainBuffer.AppendLine($Text)
        return
    }
    if ([string]::IsNullOrEmpty($Color)) {
        Write-Host $Text
    }
    else {
        Write-Host $Text -ForegroundColor $Color
    }
}

function Write-ReportBlock {
    param(
        [string]$BlockText,
        [string]$Color = ""
    )
    if ([string]::IsNullOrEmpty($BlockText)) {
        return
    }
    if ($null -ne $PlainBuffer) {
        [void]$PlainBuffer.AppendLine($BlockText)
        return
    }
    if ([string]::IsNullOrEmpty($Color)) {
        Write-Host $BlockText
    }
    else {
        Write-Host $BlockText -ForegroundColor $Color
    }
}

function Flush-ReportBuffer {
    if ($null -ne $PlainBuffer -and $PlainBuffer.Length -gt 0) {
        Write-Host ($PlainBuffer.ToString().TrimEnd("`r", "`n"))
        $PlainBuffer.Clear() | Out-Null
    }
}

function Resolve-DotNetExecutable {
    $cmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @()
    if (-not [string]::IsNullOrEmpty($env:USERPROFILE)) {
        $candidates += (Join-Path $env:USERPROFILE ".dotnet\dotnet.exe")
    }
    if (-not [string]::IsNullOrEmpty($env:HOME)) {
        $candidates += (Join-Path $env:HOME ".dotnet/dotnet")
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw "$IconFail .NET 10 SDK not found on PATH or in user-scoped .dotnet directory."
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
    "AiUserStoryWorkItemFlowTests" = "Workflow & Formatting"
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

function New-GroupBucket([string]$key) {
    return [pscustomobject]@{
        Key        = $key
        Passed     = 0
        Failed     = 0
        Skipped    = 0
        Total      = 0
        DurationMs = 0.0
        Items      = (New-Object 'System.Collections.Generic.List[object]')
    }
}

function Add-RecordToBucket([hashtable]$map, [string]$key, $record) {
    if ($map.ContainsKey($key)) {
        $b = $map[$key]
    }
    else {
        $b = New-GroupBucket $key
        $map[$key] = $b
    }

    if ($record.Status -eq "passed") { $b.Passed++ }
    elseif ($record.Status -eq "failed") { $b.Failed++ }
    else { $b.Skipped++ }

    $b.Total++
    $b.DurationMs += $record.DurationMs
    $b.Items.Add($record)
    return $b
}

function Sort-Buckets($bucketValues, [hashtable]$orderMap = $null, [bool]$failFirst = $true) {
    $list = New-Object 'System.Collections.Generic.List[object]'
    foreach ($val in $bucketValues) {
        $list.Add($val)
    }

    for ($i = 1; $i -lt $list.Count; $i++) {
        $cur = $list[$i]
        $curFail = if ($failFirst -and $cur.Failed -gt 0) { 0 } else { 1 }
        $curOrder = if ($null -ne $orderMap -and $orderMap.ContainsKey($cur.Key)) { [int]$orderMap[$cur.Key] } else { 99 }
        $j = $i - 1
        while ($j -ge 0) {
            $prev = $list[$j]
            $prevFail = if ($failFirst -and $prev.Failed -gt 0) { 0 } else { 1 }
            $prevOrder = if ($null -ne $orderMap -and $orderMap.ContainsKey($prev.Key)) { [int]$orderMap[$prev.Key] } else { 99 }

            $swap = $false
            if ($prevFail -gt $curFail) {
                $swap = $true
            }
            elseif ($prevFail -eq $curFail) {
                if ($prevOrder -gt $curOrder) {
                    $swap = $true
                }
                elseif ($prevOrder -eq $curOrder -and [string]::Compare($prev.Key, $cur.Key, [System.StringComparison]::OrdinalIgnoreCase) -gt 0) {
                    $swap = $true
                }
            }

            if (-not $swap) { break }
            $list[$j + 1] = $prev
            $j--
        }
        $list[$j + 1] = $cur
    }

    return $list
}

function Render-GroupTable([int]$labelWidth, [string]$title, $buckets, $subtotal = $null, [string]$subtotalLabel = "") {
    Write-ReportLine ""
    Write-ReportLine "  $title" "Cyan"
    $header = ("  {0,-$labelWidth}  {1,-6}  {2,5}  {3,5}  {4,5}  {5,5}  {6,9}" -f "Suite / Group", "Status", "Pass", "Fail", "Skip", "Total", "Duration")
    $sep = ("  {0}  ------  -----  -----  -----  -----  ---------" -f ("-" * $labelWidth))
    Write-ReportLine $header
    Write-ReportLine $sep "DarkGray"

    foreach ($b in $buckets) {
        $name = [string]$b.Key
        $meta = Get-GroupStatus $b.Passed $b.Failed $b.Skipped
        $shownName = if ($name.Length -le ($labelWidth - 7)) { $name } else { $name.Substring(0, $labelWidth - 10) + "..." }
        $rest = (" {0,-$($labelWidth - 7)}  {1,-6}  {2,5}  {3,5}  {4,5}  {5,5}  {6,9}" -f $shownName, $meta.Word, $b.Passed, $b.Failed, $b.Skipped, $b.Total, (Format-DurationMs $b.DurationMs))
        if ($null -ne $PlainBuffer) {
            [void]$PlainBuffer.AppendLine("  $($meta.Badge)$rest")
        }
        else {
            Write-Host -NoNewline "  $($meta.Badge)" -ForegroundColor $meta.Color
            Write-Host $rest
        }
    }

    if ($null -ne $subtotal) {
        $subMeta = Get-GroupStatus $subtotal.Passed $subtotal.Failed $subtotal.Skipped
        $subText = if ([string]::IsNullOrWhiteSpace($subtotalLabel)) { "Subtotal ($title)" } else { $subtotalLabel }
        $shownSub = if ($subText.Length -le $labelWidth) { $subText } else { $subText.Substring(0, $labelWidth - 3) + "..." }
        $subLine = ("  {0,-$labelWidth}  {1,-6}  {2,5}  {3,5}  {4,5}  {5,5}  {6,9}" -f $shownSub, $subMeta.Word, $subtotal.Passed, $subtotal.Failed, $subtotal.Skipped, $subtotal.Total, (Format-DurationMs $subtotal.DurationMs))
        Write-ReportLine $sep "DarkGray"
        Write-ReportLine $subLine $subMeta.Color
    }
}

$resultsDir = $null
$testExit = 0
$effectiveTrx = $TrxFile

try {
    if (-not [string]::IsNullOrWhiteSpace($effectiveTrx)) {
        if (-not (Test-Path -LiteralPath $effectiveTrx -PathType Leaf)) {
            throw "$IconFail Specified -TrxFile '$effectiveTrx' was not found."
        }
    }
    else {
        $dotnetBin = Resolve-DotNetExecutable
        if ([string]::IsNullOrWhiteSpace($env:DOTNET_CLI_TELEMETRY_OPTOUT)) { $env:DOTNET_CLI_TELEMETRY_OPTOUT = "1" }

        if ($Restore) {
            $restoreScript = Join-Path $ScriptDir "restore-nuget.ps1"
            if (Test-Path -LiteralPath $restoreScript) {
                & $restoreScript -LockedMode $true
            }
            else {
                & $dotnetBin restore $SolutionPath --locked-mode
            }
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }

        $resultsDir = Join-Path ([System.IO.Path]::GetTempPath()) ("sba-test-results-" + [System.Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Force -Path $resultsDir | Out-Null
        $effectiveTrx = Join-Path $resultsDir "results.trx"
        if ($UseColor) {
            Write-Host "Running SmartBacklogAssistant test suite ($Configuration)..." -ForegroundColor Cyan
        }
        else {
            Write-Host "Running SmartBacklogAssistant test suite ($Configuration)..."
        }

        $dotnetArgs = New-Object 'System.Collections.Generic.List[string]'
        $dotnetArgs.Add("test")
        $dotnetArgs.Add($SolutionPath)
        $dotnetArgs.Add("-c")
        $dotnetArgs.Add($Configuration)
        $dotnetArgs.Add("--no-restore")
        if ($NoBuild) {
            $dotnetArgs.Add("--no-build")
        }
        if (-not [string]::IsNullOrWhiteSpace($Filter)) {
            $dotnetArgs.Add("--filter")
            $dotnetArgs.Add($Filter)
        }
        $dotnetArgs.Add("--results-directory")
        $dotnetArgs.Add($resultsDir)
        $dotnetArgs.Add("--logger")
        $dotnetArgs.Add("trx;LogFileName=results.trx")
        $dotnetArgs.Add("--verbosity")
        $dotnetArgs.Add("minimal")

        if ($null -ne $ExtraArgs) {
            $skippedLeadingDash = $false
            foreach ($extra in $ExtraArgs) {
                if (-not $skippedLeadingDash -and $extra -eq "--") {
                    $skippedLeadingDash = $true
                    continue
                }
                $dotnetArgs.Add($extra)
            }
        }

        $dotnetArgArray = $dotnetArgs.ToArray()
        & $dotnetBin @dotnetArgArray
        $testExit = $LASTEXITCODE
    }

    if (-not (Test-Path -LiteralPath $effectiveTrx -PathType Leaf)) {
        throw "Expected TRX test report at '$effectiveTrx' was not generated."
    }

    # Stream TRX via XmlReader in a single forward pass to avoid full XML DOM + XPath overhead.
    $resolvedTrxPath = (Resolve-Path -LiteralPath $effectiveTrx).Path
    $unitTestClassMap = New-Object 'System.Collections.Generic.Dictionary[string, string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $rawResults = New-Object 'System.Collections.Generic.List[object]' 512

    $xmlSettings = New-Object System.Xml.XmlReaderSettings
    $xmlSettings.IgnoreWhitespace = $true
    $xmlSettings.IgnoreComments = $true
    $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Ignore
    $xmlSettings.CheckCharacters = $false

    $trxStream = $null
    $xmlReader = $null
    try {
        $trxStream = [System.IO.File]::OpenRead($resolvedTrxPath)
        $xmlReader = [System.Xml.XmlReader]::Create($trxStream, $xmlSettings)

        $currentUnitTestId = $null
        $currentResult = $null
        $inErrorInfo = $false
        $inErrorMessage = $false
        $errSb = New-Object System.Text.StringBuilder 256

        while ($xmlReader.Read()) {
            $nodeType = $xmlReader.NodeType
            if ($nodeType -eq [System.Xml.XmlNodeType]::Element) {
                switch ($xmlReader.LocalName) {
                    "UnitTest" {
                        if (-not $xmlReader.IsEmptyElement) {
                            $currentUnitTestId = $xmlReader.GetAttribute("id")
                        }
                        break
                    }
                    "TestMethod" {
                        if (-not [string]::IsNullOrEmpty($currentUnitTestId)) {
                            $cls = $xmlReader.GetAttribute("className")
                            if (-not [string]::IsNullOrWhiteSpace($cls)) {
                                $unitTestClassMap[$currentUnitTestId] = $cls
                            }
                        }
                        break
                    }
                    "UnitTestResult" {
                        $entry = [pscustomobject]@{
                            RawName  = [string]$xmlReader.GetAttribute("testName")
                            TestId   = [string]$xmlReader.GetAttribute("testId")
                            Outcome  = [string]$xmlReader.GetAttribute("outcome")
                            Duration = [string]$xmlReader.GetAttribute("duration")
                            ErrorMsg = ""
                        }
                        $rawResults.Add($entry)
                        if (-not $xmlReader.IsEmptyElement) {
                            $currentResult = $entry
                            $inErrorInfo = $false
                            $inErrorMessage = $false
                            $errSb.Clear() | Out-Null
                        }
                        break
                    }
                    "ErrorInfo" {
                        if ($null -ne $currentResult -and -not $xmlReader.IsEmptyElement) {
                            $inErrorInfo = $true
                        }
                        break
                    }
                    "Message" {
                        if ($inErrorInfo -and $null -ne $currentResult -and -not $xmlReader.IsEmptyElement) {
                            $inErrorMessage = $true
                            $errSb.Clear() | Out-Null
                        }
                        break
                    }
                }
            }
            elseif ($nodeType -eq [System.Xml.XmlNodeType]::Text -or
                    $nodeType -eq [System.Xml.XmlNodeType]::CDATA -or
                    $nodeType -eq [System.Xml.XmlNodeType]::SignificantWhitespace) {
                if ($inErrorMessage) {
                    [void]$errSb.Append($xmlReader.Value)
                }
            }
            elseif ($nodeType -eq [System.Xml.XmlNodeType]::EndElement) {
                switch ($xmlReader.LocalName) {
                    "Message" {
                        if ($inErrorMessage -and $null -ne $currentResult) {
                            $rawErr = $errSb.ToString()
                            if (-not [string]::IsNullOrWhiteSpace($rawErr)) {
                                $errLines = @($rawErr -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne "" })
                                if ($errLines.Count -gt 0) {
                                    $takeCount = [Math]::Min(2, $errLines.Count)
                                    $joined = ($errLines[0..($takeCount - 1)] -join " | ")
                                    $currentResult.ErrorMsg = if ($joined.Length -le 180) { $joined } else { $joined.Substring(0, 177) + "..." }
                                }
                            }
                        }
                        $inErrorMessage = $false
                        break
                    }
                    "ErrorInfo" { $inErrorInfo = $false; break }
                    "UnitTestResult" { $currentResult = $null; $inErrorInfo = $false; $inErrorMessage = $false; break }
                    "UnitTest" { $currentUnitTestId = $null; break }
                }
            }
        }
    }
    finally {
        if ($null -ne $xmlReader) { $xmlReader.Dispose() }
        if ($null -ne $trxStream) { $trxStream.Dispose() }
    }

    $totalPassed = 0
    $totalFailed = 0
    $totalSkipped = 0
    $totalMs = 0.0
    $classBuckets = @{}
    $layerBuckets = @{}
    $domainBuckets = @{}
    $hybridBuckets = @{}
    $failedList = New-Object 'System.Collections.Generic.List[object]'
    $slowestList = New-Object 'System.Collections.Generic.List[object]'
    $labelMax = 34
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture

    foreach ($raw in $rawResults) {
        $rawName = if ([string]::IsNullOrEmpty($raw.RawName)) { "UnknownTest" } else { $raw.RawName }
        $testId = $raw.TestId
        $outcome = $raw.Outcome
        $durationText = $raw.Duration

        $durMs = 0.0
        $parsedTs = [TimeSpan]::Zero
        if (-not [string]::IsNullOrWhiteSpace($durationText) -and [TimeSpan]::TryParse($durationText, $invariant, [ref]$parsedTs)) {
            $durMs = $parsedTs.TotalMilliseconds
        }
        $totalMs += $durMs

        $trxClass = if (-not [string]::IsNullOrEmpty($testId) -and $unitTestClassMap.ContainsKey($testId)) { $unitTestClassMap[$testId] } else { "" }
        $fullClass = if (-not [string]::IsNullOrWhiteSpace($trxClass)) {
            $commaIdx = $trxClass.IndexOf(',')
            if ($commaIdx -ge 0) { $trxClass.Substring(0, $commaIdx).Trim() } else { $trxClass.Trim() }
        }
        else {
            ""
        }

        $parenIdx = $rawName.IndexOf("(")
        $prefix = if ($parenIdx -ge 0) { $rawName.Substring(0, $parenIdx) } else { $rawName }
        $suffix = if ($parenIdx -ge 0) { $rawName.Substring($parenIdx) } else { "" }

        if ([string]::IsNullOrWhiteSpace($fullClass)) {
            $lastDot = $prefix.LastIndexOf(".")
            if ($lastDot -gt 0) {
                $fullClass = $prefix.Substring(0, $lastDot)
            }
        }

        $shortClassDot = $fullClass.LastIndexOf(".")
        $shortClass = if ($shortClassDot -ge 0) { $fullClass.Substring($shortClassDot + 1) } elseif (-not [string]::IsNullOrWhiteSpace($fullClass)) { $fullClass } else { "UnknownSuite" }
        $layer = Resolve-TestLayer $fullClass $shortClass
        $domain = Resolve-TestDomain $shortClass $layer

        $dotSegments = $prefix.Split(".")
        $shortPrefix = if ($dotSegments.Length -ge 2) {
            "$($dotSegments[$dotSegments.Length - 2]).$($dotSegments[$dotSegments.Length - 1])"
        }
        else {
            "$shortClass.$prefix"
        }
        $displayTitle = $shortPrefix.Replace("_", " ") + $suffix

        if ($outcome -ieq "Passed") {
            $status = "passed"; $badge = "[PASS]"; $color = "Green"; $totalPassed++
        }
        elseif ($outcome -ieq "Failed") {
            $status = "failed"; $badge = "[FAIL]"; $color = "Red"; $totalFailed++
        }
        else {
            $status = "skipped"; $badge = "[SKIP]"; $color = "Yellow"; $totalSkipped++
        }

        $rec = [pscustomobject]@{
            RawName     = $rawName
            DisplayName = $displayTitle
            FullClass   = $fullClass
            ShortClass  = $shortClass
            Layer       = $layer
            Domain      = $domain
            Status      = $status
            Badge       = $badge
            Color       = $color
            DurationMs  = $durMs
            ErrorMsg    = $raw.ErrorMsg
        }

        $candLen = $shortClass.Length + 7
        if ($candLen -gt $labelMax) { $labelMax = $candLen }

        if ($status -eq "failed") {
            $failedList.Add($rec)
        }

        if ($TopSlowest -gt 0) {
            $inserted = $false
            for ($si = 0; $si -lt $slowestList.Count; $si++) {
                $curSlow = $slowestList[$si]
                if ($durMs -gt $curSlow.DurationMs -or
                    ($durMs -eq $curSlow.DurationMs -and [string]::Compare($displayTitle, $curSlow.DisplayName, [System.StringComparison]::OrdinalIgnoreCase) -lt 0)) {
                    $slowestList.Insert($si, $rec)
                    $inserted = $true
                    break
                }
            }
            if (-not $inserted -and $slowestList.Count -lt $TopSlowest) {
                $slowestList.Add($rec)
            }
            if ($slowestList.Count -gt $TopSlowest) {
                $slowestList.RemoveAt($slowestList.Count - 1)
            }
        }

        [void](Add-RecordToBucket $classBuckets $shortClass $rec)
        [void](Add-RecordToBucket $layerBuckets $layer $rec)
        [void](Add-RecordToBucket $domainBuckets $domain $rec)

        if (-not $hybridBuckets.ContainsKey($layer)) {
            $hybridBuckets[$layer] = @{}
        }
        [void](Add-RecordToBucket $hybridBuckets[$layer] $shortClass $rec)
    }

    $totalTests = $rawResults.Count
    $totalSuites = $classBuckets.Count
    $labelWidth = [Math]::Min($labelMax, 46)
    $modeLabel = switch ($NormalizedGroupBy) {
        "hybrid" { "Layer -> Class" }
        "layer"  { "Layer" }
        "class"  { "Class" }
        "domain" { "Functional Domain" }
    }

    Write-ReportLine ""
    Write-ReportLine "===================================================================================="
    Write-ReportLine "  Test Report - Grouped Summary ($modeLabel)"
    Write-ReportLine "===================================================================================="

    $mdLines = New-Object 'System.Collections.Generic.List[string]'
    $mdLines.Add("## SmartBacklogAssistant Test Report ($Configuration)")
    $mdLines.Add("")
    $mdLines.Add("- **Outcome:** $(if ($totalFailed -eq 0) { 'PASSED' } else { 'FAILED' }) | **Passed:** $totalPassed | **Failed:** $totalFailed | **Skipped:** $totalSkipped | **Total:** $totalTests | **Suites:** $totalSuites | **Duration:** $(Format-DurationMs $totalMs) | **Grouping:** ``$NormalizedGroupBy``")
    $mdLines.Add("")

    if ($totalTests -eq 0) {
        Write-ReportLine ""
        Write-ReportLine "  $IconWarn No test results found in TRX report." "Yellow"
    }
    elseif ($NormalizedGroupBy -eq "hybrid") {
        $mdLines.Add("| Layer | Suite | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---|---:|---:|---:|---:|---:|")
        $sortedLayers = Sort-Buckets $layerBuckets.Values $LayerOrder $false
        foreach ($lb in $sortedLayers) {
            $layerName = $lb.Key
            $sortedClasses = Sort-Buckets $hybridBuckets[$layerName].Values $null $true
            Render-GroupTable $labelWidth "[$layerName] ($($sortedClasses.Count) suites)" $sortedClasses $lb "Subtotal ($layerName)"
            foreach ($cb in $sortedClasses) {
                $meta = Get-GroupStatus $cb.Passed $cb.Failed $cb.Skipped
                $mdLines.Add("| $layerName | ``$($cb.Key)`` | $($meta.Word) | $($cb.Passed) | $($cb.Failed) | $($cb.Skipped) | $($cb.Total) | $(Format-DurationMs $cb.DurationMs) |")
            }
            $subMeta = Get-GroupStatus $lb.Passed $lb.Failed $lb.Skipped
            $mdLines.Add("| **$layerName Subtotal** | **$($sortedClasses.Count) suites** | **$($subMeta.Word)** | **$($lb.Passed)** | **$($lb.Failed)** | **$($lb.Skipped)** | **$($lb.Total)** | **$(Format-DurationMs $lb.DurationMs)** |")
        }
    }
    elseif ($NormalizedGroupBy -eq "layer") {
        $mdLines.Add("| Layer | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $sortedLayers = Sort-Buckets $layerBuckets.Values $LayerOrder $false
        Render-GroupTable $labelWidth "[Layers]" $sortedLayers $null
        foreach ($lb in $sortedLayers) {
            $meta = Get-GroupStatus $lb.Passed $lb.Failed $lb.Skipped
            $mdLines.Add("| $($lb.Key) | $($meta.Word) | $($lb.Passed) | $($lb.Failed) | $($lb.Skipped) | $($lb.Total) | $(Format-DurationMs $lb.DurationMs) |")
        }
    }
    elseif ($NormalizedGroupBy -eq "class") {
        $mdLines.Add("| Suite | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $sortedClasses = Sort-Buckets $classBuckets.Values $null $true
        Render-GroupTable $labelWidth "[Test Classes] ($($sortedClasses.Count) suites)" $sortedClasses $null
        foreach ($cb in $sortedClasses) {
            $meta = Get-GroupStatus $cb.Passed $cb.Failed $cb.Skipped
            $mdLines.Add("| ``$($cb.Key)`` | $($meta.Word) | $($cb.Passed) | $($cb.Failed) | $($cb.Skipped) | $($cb.Total) | $(Format-DurationMs $cb.DurationMs) |")
        }
    }
    elseif ($NormalizedGroupBy -eq "domain") {
        $mdLines.Add("| Domain | Status | Passed | Failed | Skipped | Total | Duration |")
        $mdLines.Add("|---|---|---:|---:|---:|---:|---:|")
        $sortedDomains = Sort-Buckets $domainBuckets.Values $DomainOrder $true
        Render-GroupTable $labelWidth "[Functional Domains] ($($sortedDomains.Count) domains)" $sortedDomains $null
        foreach ($db in $sortedDomains) {
            $meta = Get-GroupStatus $db.Passed $db.Failed $db.Skipped
            $mdLines.Add("| $($db.Key) | $($meta.Word) | $($db.Passed) | $($db.Failed) | $($db.Skipped) | $($db.Total) | $(Format-DurationMs $db.DurationMs) |")
        }
    }

    if ($IsVerbose -and $totalTests -gt 0) {
        Write-ReportLine ""
        Write-ReportLine "-------------------- Test Results (Grouped Per-Test Breakdown) --------------------"
        $mdLines.Add("")
        $mdLines.Add("<details>")
        $mdLines.Add("<summary>Per-Test Breakdown ($totalTests tests)</summary>")
        $mdLines.Add("")

        $verboseSections = New-Object 'System.Collections.Generic.List[object]'
        if ($NormalizedGroupBy -eq "domain") {
            foreach ($db in (Sort-Buckets $domainBuckets.Values $DomainOrder $true)) {
                $verboseSections.Add([pscustomobject]@{ Header = $db.Key; Items = $db.Items })
            }
        }
        elseif ($NormalizedGroupBy -eq "layer") {
            foreach ($lb in (Sort-Buckets $layerBuckets.Values $LayerOrder $false)) {
                $verboseSections.Add([pscustomobject]@{ Header = $lb.Key; Items = $lb.Items })
            }
        }
        elseif ($NormalizedGroupBy -eq "class") {
            foreach ($cb in (Sort-Buckets $classBuckets.Values $null $true)) {
                $firstLayer = $cb.Items[0].Layer
                $verboseSections.Add([pscustomobject]@{ Header = "[$firstLayer] $($cb.Key)"; Items = $cb.Items })
            }
        }
        else {
            foreach ($lb in (Sort-Buckets $layerBuckets.Values $LayerOrder $false)) {
                foreach ($cb in (Sort-Buckets $hybridBuckets[$lb.Key].Values $null $true)) {
                    $verboseSections.Add([pscustomobject]@{ Header = "[$($lb.Key)] $($cb.Key)"; Items = $cb.Items })
                }
            }
        }

        foreach ($sec in $verboseSections) {
            $sortedItems = New-Object 'System.Collections.Generic.List[object]'
            foreach ($item in $sec.Items) {
                $sortedItems.Add($item)
            }
            for ($si = 1; $si -lt $sortedItems.Count; $si++) {
                $curItem = $sortedItems[$si]
                $curFail = if ($curItem.Status -eq "failed") { 0 } else { 1 }
                $sj = $si - 1
                while ($sj -ge 0) {
                    $prevItem = $sortedItems[$sj]
                    $prevFail = if ($prevItem.Status -eq "failed") { 0 } else { 1 }
                    if ($prevFail -lt $curFail -or
                        ($prevFail -eq $curFail -and [string]::Compare($prevItem.DisplayName, $curItem.DisplayName, [System.StringComparison]::OrdinalIgnoreCase) -le 0)) {
                        break
                    }
                    $sortedItems[$sj + 1] = $prevItem
                    $sj--
                }
                $sortedItems[$sj + 1] = $curItem
            }

            $secSb = New-Object System.Text.StringBuilder
            [void]$secSb.AppendLine("")
            [void]$secSb.AppendLine("  $($sec.Header) ($($sortedItems.Count) tests)")
            $mdLines.Add("#### $($sec.Header) ($($sortedItems.Count) tests)")
            foreach ($item in $sortedItems) {
                $dur = Format-DurationMs $item.DurationMs
                [void]$secSb.AppendLine("    $($item.Badge) $($item.DisplayName) ($dur)")
                $mdLines.Add("- ``$($item.Badge)`` $($item.DisplayName) ($dur)")
            }
            Write-ReportBlock $secSb.ToString().TrimEnd("`r", "`n")
        }

        $mdLines.Add("")
        $mdLines.Add("</details>")
    }

    if ($failedList.Count -gt 0) {
        Write-ReportLine ""
        Write-ReportLine "  $IconFail Failed Tests ($($failedList.Count)):" "Red"
        $mdLines.Add("")
        $mdLines.Add("### Failed Tests ($($failedList.Count))")
        $mdLines.Add("")
        $failSb = New-Object System.Text.StringBuilder
        foreach ($item in $failedList) {
            $dur = Format-DurationMs $item.DurationMs
            [void]$failSb.AppendLine("    [FAIL] $IconFail $($item.DisplayName) ($dur)")
            if (-not [string]::IsNullOrWhiteSpace($item.ErrorMsg)) {
                [void]$failSb.AppendLine("           Reason: $($item.ErrorMsg)")
                $mdLines.Add("- ``$($item.DisplayName)`` ($dur) - ``$($item.ErrorMsg)``")
            }
            else {
                $mdLines.Add("- ``$($item.DisplayName)`` ($dur)")
            }
        }
        Write-ReportBlock $failSb.ToString().TrimEnd("`r", "`n") "Red"
    }

    if ($TopSlowest -gt 0 -and $slowestList.Count -gt 0) {
        Write-ReportLine ""
        Write-ReportLine "  Slowest Tests (Top $($slowestList.Count)):"
        $mdLines.Add("")
        $mdLines.Add("### Slowest Tests (Top $($slowestList.Count))")
        $mdLines.Add("")
        $mdLines.Add("| # | Test | Layer | Duration |")
        $mdLines.Add("|---:|---|---|---:|")
        $slowSb = New-Object System.Text.StringBuilder
        $rank = 1
        foreach ($item in $slowestList) {
            $dur = Format-DurationMs $item.DurationMs
            [void]$slowSb.AppendLine("    $rank. $($item.Badge) $($item.DisplayName) ($dur)")
            $mdLines.Add("| $rank | ``$($item.DisplayName)`` | $($item.Layer) | $dur |")
            $rank++
        }
        Write-ReportBlock $slowSb.ToString().TrimEnd("`r", "`n") "Gray"
    }

    Write-ReportLine ""
    Write-ReportLine "===================================================================================="
    $summaryColor = if ($totalFailed -eq 0) { "Green" } else { "Red" }
    $summaryIcon = if ($totalFailed -gt 0) { $IconFail } elseif ($totalSkipped -gt 0) { $IconWarn } else { $IconOk }
    Write-ReportLine "  $summaryIcon Summary: Passed: $totalPassed, Failed: $totalFailed, Skipped: $totalSkipped, Total: $totalTests | Suites: $totalSuites | Duration: $(Format-DurationMs $totalMs)" $summaryColor
    if (-not $IsVerbose) {
        Write-ReportLine "  View: -GroupBy $NormalizedGroupBy (options: hybrid, layer, class, domain) | Run with -Details for per-test lines" "DarkGray"
    }
    else {
        Write-ReportLine "  View: -GroupBy $NormalizedGroupBy -Details" "DarkGray"
    }
    Write-ReportLine "===================================================================================="
    Flush-ReportBuffer

    $markdownContent = ($mdLines -join "`n") + "`n"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    if (-not [string]::IsNullOrWhiteSpace($MarkdownPath)) {
        $parent = Split-Path -Parent $MarkdownPath
        if (-not [string]::IsNullOrWhiteSpace($parent)) {
            New-Item -ItemType Directory -Force -Path $parent | Out-Null
        }
        [System.IO.File]::WriteAllText($MarkdownPath, $markdownContent, $utf8NoBom)
    }
    if (-not $NoStepSummary -and -not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
        [System.IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, $markdownContent, $utf8NoBom)
    }

    if ($testExit -eq 0 -and $totalFailed -gt 0) {
        $testExit = 1
    }
    exit $testExit
}
finally {
    if ($null -ne $resultsDir -and (Test-Path -LiteralPath $resultsDir)) {
        Remove-Item -Path $resultsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
