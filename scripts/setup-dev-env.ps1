[CmdletBinding()]
param(
    [string]$Workspace = "",
    [switch]$InitWorkspace,
    [switch]$VerifyBuild,
    [switch]$Help
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = (Resolve-Path -LiteralPath (Join-Path $ScriptDir "..")).Path
$SolutionPath = Join-Path $RepoRoot "SmartBacklogAssistant.slnx"

if ($Help) {
    @"
Usage: .\scripts\setup-dev-env.ps1 [OPTIONS]

Pre-flight developer environment bootstrap and readiness check for SmartBacklogAssistant (Issue #31 / SBA-105).
Verifies .NET 10 SDK availability (including `$HOME\.dotnet), workspace folders,
masked AI provider credential status across Process/User scopes, Copilot/GitHub CLI, and Podman/Docker/WSL2 readiness.

Parameters:
  -Workspace <path>    Inspect (or initialize with -InitWorkspace) a specific SBA workspace root
  -InitWorkspace       Create <workspace>\smart-backlog-assistant\{in,out} if missing
  -VerifyBuild         Run locked NuGet restore, Release -warnaserror build, and grouped test suite
  -Help                Show this help message
"@ | Write-Host
    exit 0
}

function Mask-Secret {
    param([string]$Value)
    if ([string]::IsNullOrEmpty($Value)) {
        return "(not set)"
    }
    if ($Value.Length -le 4) {
        return "****"
    }
    return "****" + $Value.Substring($Value.Length - 4)
}

function Resolve-DotNetExecutable {
    $cmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($cmd) {
        return @{ Path = $cmd.Source; ViaUserHome = $false }
    }

    $candidates = @()
    if ($env:USERPROFILE) {
        $candidates += (Join-Path $env:USERPROFILE ".dotnet\dotnet.exe")
    }
    if ($env:HOME) {
        $candidates += (Join-Path $env:HOME ".dotnet\dotnet.exe")
        $candidates += (Join-Path $env:HOME ".dotnet/dotnet")
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return @{ Path = $candidate; ViaUserHome = $true }
        }
    }

    return $null
}

function Get-ScopedEnvValue {
    param([string]$Name)
    foreach ($scope in @("Process", "User", "Machine")) {
        $val = [System.Environment]::GetEnvironmentVariable($Name, $scope)
        if (-not [string]::IsNullOrWhiteSpace($val)) {
            return @{ Value = $val.Trim(); Scope = $scope }
        }
    }
    return $null
}

Write-Host "=== SmartBacklogAssistant Developer Environment Pre-Flight (Windows) ==="
Write-Host ("Repository : {0}" -f $RepoRoot)

$failures = 0

# 1. .NET 10 SDK Check
$dotnetInfo = Resolve-DotNetExecutable
$dotnetBin = $null
if ($null -eq $dotnetInfo) {
    Write-Host "[FAIL] .NET 10 SDK not found on PATH or in `$HOME\.dotnet."
    Write-Host "       Install .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
    $failures++
}
else {
    $dotnetBin = $dotnetInfo.Path
    $dotnetVersion = ""
    try {
        $dotnetVersion = (& $dotnetBin --version 2>$null | Select-Object -First 1)
        if ($null -ne $dotnetVersion) {
            $dotnetVersion = $dotnetVersion.ToString().Trim()
        }
    }
    catch {
        $dotnetVersion = ""
    }

    $major = 0
    if ($dotnetVersion -match "^(\d+)\.") {
        $major = [int]$Matches[1]
    }

    if ($major -lt 10) {
        Write-Host ("[FAIL] Found .NET SDK '{0}' at '{1}', but .NET 10.0+ SDK is required." -f $dotnetVersion, $dotnetBin)
        $failures++
    }
    else {
        Write-Host ("[OK]   .NET SDK {0} ({1})" -f $dotnetVersion, $dotnetBin)
        if ($dotnetInfo.ViaUserHome) {
            Write-Host "[INFO] Add user-scoped .NET to PATH: `$env:PATH = `"`$env:USERPROFILE\.dotnet;`$env:PATH`""
        }
    }
}

# 2. Workspace Root Check
$effectiveWorkspace = if (-not [string]::IsNullOrWhiteSpace($Workspace)) {
    $Workspace.Trim()
}
elseif (-not [string]::IsNullOrWhiteSpace($env:SBA_WORKSPACE_ROOT)) {
    $env:SBA_WORKSPACE_ROOT.Trim()
}
else {
    "c:\workspace"
}

$sbaProjectRoot = Join-Path $effectiveWorkspace "smart-backlog-assistant"
$sbaInDir = Join-Path $sbaProjectRoot "in"
$sbaOutDir = Join-Path $sbaProjectRoot "out"

if ($InitWorkspace) {
    New-Item -ItemType Directory -Force -Path $sbaInDir | Out-Null
    New-Item -ItemType Directory -Force -Path $sbaOutDir | Out-Null
    Write-Host ("[OK]   Workspace initialized: {0} (in + out ready)" -f $sbaProjectRoot)
}
elseif ((Test-Path -LiteralPath $sbaInDir -PathType Container) -and (Test-Path -LiteralPath $sbaOutDir -PathType Container)) {
    Write-Host ("[OK]   Workspace ready: {0}" -f $sbaProjectRoot)
}
else {
    Write-Host ("[INFO] Workspace root: {0} (run with -InitWorkspace or set SBA_WORKSPACE_ROOT)" -f $effectiveWorkspace)
}

# 3. AI Provider Credentials & CLI Readiness (Masked Only)
Write-Host ""
Write-Host "--- AI Provider Readiness (Secrets Masked) ---"
$envGroups = @(
    @{ Label = "Google Gemini "; Vars = @("GEMINI_API_KEY", "GOOGLE_API_KEY", "AI_API_KEY") },
    @{ Label = "OpenAI Gateway"; Vars = @("OPENAI_API_KEY") },
    @{ Label = "xAI Grok      "; Vars = @("XAI_API_KEY", "GROK_API_KEY") },
    @{ Label = "Azure OpenAI  "; Vars = @("AZURE_OPENAI_API_KEY") },
    @{ Label = "Anthropic     "; Vars = @("ANTHROPIC_API_KEY") },
    @{ Label = "GitHub Token  "; Vars = @("GITHUB_TOKEN", "GH_TOKEN") }
)

foreach ($group in $envGroups) {
    $found = $null
    $foundName = ""
    foreach ($varName in $group.Vars) {
        $resolved = Get-ScopedEnvValue -Name $varName
        if ($null -ne $resolved) {
            $found = $resolved
            $foundName = $varName
            break
        }
    }

    if ($null -ne $found) {
        Write-Host ("[OK]   {0} : {1} [{2}] ({3})" -f $group.Label, $foundName, (Mask-Secret $found.Value), $found.Scope)
    }
    else {
        Write-Host ("[INFO] {0} : not set (optional; or use --offline / 'backlog keys set')" -f $group.Label)
    }
}

$copilotCmd = Get-Command "copilot" -ErrorAction SilentlyContinue
if ($copilotCmd) {
    Write-Host ("[OK]   Copilot CLI   : {0}" -f $copilotCmd.Source)
}
else {
    Write-Host "[INFO] Copilot CLI   : not found on PATH (optional for copilot-sdk)"
}

$ghCmd = Get-Command "gh" -ErrorAction SilentlyContinue
if ($ghCmd) {
    Write-Host ("[OK]   GitHub CLI    : {0}" -f $ghCmd.Source)
}
else {
    Write-Host "[INFO] GitHub CLI    : not found on PATH (optional)"
}

# 4. Container & WSL2 Readiness
Write-Host ""
Write-Host "--- Container & Virtualization Tooling ---"
$podmanCmd = Get-Command "podman" -ErrorAction SilentlyContinue
$dockerCmd = Get-Command "docker" -ErrorAction SilentlyContinue
if ($podmanCmd) {
    Write-Host ("[OK]   Podman        : {0}" -f $podmanCmd.Source)
}
elseif ($dockerCmd) {
    Write-Host ("[OK]   Docker        : {0}" -f $dockerCmd.Source)
}
else {
    Write-Host "[INFO] Container CLI : neither podman nor docker found on PATH (optional)"
}

$wslCmd = Get-Command "wsl" -ErrorAction SilentlyContinue
if ($wslCmd) {
    Write-Host ("[OK]   WSL2 CLI      : {0}" -f $wslCmd.Source)
}
else {
    Write-Host "[INFO] WSL2 CLI      : not found (optional)"
}

if ($failures -gt 0) {
    Write-Host ""
    Write-Host ("[FAIL] Pre-flight failed with {0} required dependency issue(s)." -f $failures) -ForegroundColor Red
    exit 1
}

if ($VerifyBuild) {
    Write-Host ""
    Write-Host "--- Verifying Locked Restore, Release Build & Grouped Tests ---"
    & (Join-Path $ScriptDir "restore-nuget.ps1") -LockedMode:$true -Solution $SolutionPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnetBin build $SolutionPath -c Release --no-restore -p:TreatWarningsAsErrors=true
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & (Join-Path $ScriptDir "test.ps1") -Configuration Release -NoBuild
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host ""
Write-Host "[OK]   Developer environment pre-flight complete."
