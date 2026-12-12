#Requires -Version 7.0
<#
.SYNOPSIS
    Runs the sy11a-lint Windows acceptance suite for the legacy profile (case 0006, R-096).

.DESCRIPTION
    Boots up a work directory under [IO.Path]::GetTempPath() (or the one given
    in -WorkDir), copies fixtures/legacy-windows/repo into <WorkDir>/repo and
    turns it into a git repository on 'main', installs the named version of
    Sy11a.Lint into <WorkDir>/tool, and writes <WorkDir>/workspace/gate.json
    from gate.template.json.

    For each case under fixtures/legacy-windows/cases/:
      * creates a 'case-NN' branch from main,
      * applies the case's apply/ directory, removes paths in delete.txt,
      * lets the case ship its own BannedSymbols.txt / verdicts.yaml,
        or generates the verdict when expected.verdictFromFailing is true,
      * runs `sy11a-lint check --changed --workspace <WorkDir>/workspace`
        with the fixture as the working directory (output captured to
        <WorkDir>/logs/<NN>.log),
      * reads the newest *-check.json report the run wrote,
      * compares it against the case's expected.json (sets of (id, file),
        with messageContains as a substring of the finding's message),
      * restores the workspace to its pre-case state, switches back to main,
        and cleans the tree (preserving the 'packages/' directory).

    Prints one line per case ("PASS NN name" or "FAIL NN name: <difference>")
    and a final "<n> passed, <m> failed" tally. Exits 0 when every case
    passes, 1 when any case fails, 2 when a prerequisite or setup step
    fails.

.PARAMETER Version
    Mandatory. The plain x.y.z version of Sy11a.Lint to install from
    GitHub Packages (the user's NuGet configuration supplies the source
    and credential per R-090; this script passes neither). A build
    metadata suffix like '0.21.0+local' is rejected up front: the engine
    version check rejects it too, but a clear message here keeps the
    'dotnet tool install' call from being wasted.

.PARAMETER WorkDir
    The work directory (created if missing). Defaults to a timestamped
    directory under [IO.Path]::GetTempPath(). Holds repo, workspace, tool
    and logs subdirectories.

.PARAMETER Case
    Optional list of case-number prefixes (e.g. '05', or '02','07') to
    limit the run. By default every case under fixtures/legacy-windows/
    cases/ runs.

.PARAMETER DryRun
    Linux-friendly smoke test. Builds with the 'dotnet' tool and the
    Sdk.slnf filter, and runs only the cases whose expected.json has
    'sdkOnly': true. Cases with 'windowsDotnetOnly': true run only
    here, in -DryRun on Windows (unsandboxed dotnet build); elsewhere
    they print SKIP. On Windows -DryRun still uses 'dotnet', so the
    MSBuild prerequisite check is skipped there too.

.NOTES
    Set-StrictMode -Version Latest is in effect. Every variable is
    declared, every property access on a JSON-shaped PSCustomObject is
    routed through Get-FieldValue so a missing field under strict mode
    does not throw, and the report-comparison logic treats missing
    lists (e.g. 'accepted' when there are no verdicts) as empty.

.EXAMPLE
    pwsh fixtures/legacy-windows/Run-LegacyAcceptance.ps1 -Version 0.21.0

    Operator's release run on Windows.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string] $Version,

    [string] $WorkDir = (Join-Path ([IO.Path]::GetTempPath()) ('sy11a-acceptance-' + (Get-Date).ToString('yyyyMMdd-HHmmss'))),

    [string[]] $Case,

    [switch] $DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ----- layout -----

$scriptRoot = $PSScriptRoot
if (-not $scriptRoot) {
    $scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Definition
}

$casesRoot = Join-Path $scriptRoot 'cases'
$fixtureRepo = Join-Path $scriptRoot 'repo'
$fixtureWorkspace = Join-Path $scriptRoot 'workspace'
$gateTemplatePath = Join-Path $fixtureWorkspace 'gate.template.json'
$fixtureBannedPath = Join-Path $fixtureWorkspace 'BannedSymbols.txt'

if (-not (Test-Path -LiteralPath $casesRoot)) {
    Write-Host "cases directory not found: $casesRoot"
    exit 2
}
if (-not (Test-Path -LiteralPath $fixtureRepo)) {
    Write-Host "fixture repo not found: $fixtureRepo"
    exit 2
}

# ----- helpers -----

function Test-CommandExists {
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)] [string] $Name)
    return $null -ne (Get-Command -Name $Name -ErrorAction SilentlyContinue)
}

function Find-MSBuild17 {
    [CmdletBinding()]
    [OutputType([string])]
    param()
    if (-not $IsWindows) { return $null }
    $pf = ${env:ProgramFiles(x86)}
    if (-not $pf) { return $null }
    $vswhere = Join-Path (Join-Path $pf 'Microsoft Visual Studio') (Join-Path 'Installer' 'vswhere.exe')
    if (-not (Test-Path -LiteralPath $vswhere)) { return $null }

    $path = $null
    try {
        $lines = & $vswhere -latest -requires 'Microsoft.Component.MSBuild' -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null
        if ($lines) {
            $first = @($lines | Select-Object -First 1)
            if ($first.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($first[0])) {
                $path = $first[0].Trim()
            }
        }
    } catch {
        return $null
    }
    if (-not $path -or -not (Test-Path -LiteralPath $path)) { return $null }

    $verLine = $null
    try {
        $output = & $path -version -nologo 2>$null
        if ($output) {
            $firstOut = @($output | Select-Object -First 1)
            if ($firstOut.Count -gt 0) {
                $verLine = ($firstOut[0].ToString()).Trim()
            }
        }
    } catch {
        return $null
    }
    if (-not $verLine -or $verLine -notmatch '^\s*(\d+(?:\.\d+)+)') { return $null }

    try {
        $msv = [version]$Matches[1]
    } catch {
        return $null
    }
    if ($msv.Major -lt 17) { return $null }
    if ($msv.Major -eq 17 -and $msv.Minor -lt 8) { return $null }
    return $path
}

function Test-VersionFormat {
    [CmdletBinding()]
    param([Parameter(Mandatory)] [string] $Value)
    if ($Value.Contains('+')) {
        Write-Host 'unsupported version suffix: a + (build metadata) is not allowed; use a plain x.y.z'
        exit 2
    }
    if ($Value -notmatch '^\d+\.\d+\.\d+(-[A-Za-z0-9\.\-]+)?$') {
        Write-Host 'unsupported version format: expected x.y.z (with an optional pre-release suffix)'
        exit 2
    }
}

function Assert-Prerequisites {
    [CmdletBinding()]
    param()

    if (-not $DryRun -and -not $IsWindows) {
        Write-Host 'the real run needs Windows; use -DryRun'
        exit 2
    }

    $missing = @()
    if (-not (Test-CommandExists 'git')) { $missing += 'git' }
    if (-not (Test-CommandExists 'dotnet')) { $missing += 'dotnet (.NET SDK on PATH)' }
    if ($IsWindows -and -not $DryRun) {
        $msb = Find-MSBuild17
        if (-not $msb) { $missing += 'MSBuild 17.8+ (not found via vswhere)' }
    }
    if ($missing.Count -gt 0) {
        foreach ($m in $missing) { Write-Host "missing: $m" }
        exit 2
    }
}

function Resolve-BuildSelector {
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param()
    if ($DryRun) {
        return [pscustomobject]@{ Tool = 'dotnet'; Solution = 'Sdk.slnf' }
    }
    return [pscustomobject]@{ Tool = 'msbuild'; Solution = 'Legacy.sln' }
}

function Resolve-ToolExecutable {
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)] [string] $ToolDir)
    $exeName = if ($IsWindows) { 'sy11a-lint.exe' } else { 'sy11a-lint' }
    Join-Path $ToolDir $exeName
}

function Install-Sy11aLintTool {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $ToolDir,
        [Parameter(Mandatory)] [string] $V
    )
    if (Test-Path -LiteralPath $ToolDir) {
        Remove-Item -LiteralPath $ToolDir -Recurse -Force
    }
    $null = New-Item -ItemType Directory -Path $ToolDir -Force
    Write-Host "installing Sy11a.Lint $V"
    $output = & dotnet tool install 'Sy11a.Lint' --version $V --tool-path $ToolDir 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        Write-Host "tool install failed (exit $LASTEXITCODE): $output"
        exit 2
    }
}

function Copy-FixtureTree {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Source,
        [Parameter(Mandatory)] [string] $Destination
    )
    if (-not (Test-Path -LiteralPath $Source)) { return }

    # Canonical source path so the relative-path math below is reliable
    # whatever the caller passed for -Source (trailing slash, ., links).
    $srcFull = (Get-Item -LiteralPath $Source).FullName.TrimEnd('\', '/')

    foreach ($item in @(Get-ChildItem -LiteralPath $srcFull -Recurse -Force)) {
        $rel = $item.FullName.Substring($srcFull.Length).TrimStart('\', '/')
        if ([string]::IsNullOrEmpty($rel)) { continue }

        if ($item.PSIsContainer) {
            $targetDir = Join-Path $Destination $rel
            if (-not (Test-Path -LiteralPath $targetDir)) {
                $null = New-Item -ItemType Directory -Path $targetDir -Force
            }
            continue
        }

        # Files whose name ends in `.fixture` are MSBuild files the gate
        # would otherwise scan here; drop the suffix on copy so the
        # destination holds the real names (X.csproj.fixture -> X.csproj).
        $name = $item.Name
        if ($name.EndsWith('.fixture')) {
            $name = $name.Substring(0, $name.Length - 8)
        }
        $parent = Split-Path -Parent (Join-Path $Destination $rel)
        if (-not (Test-Path -LiteralPath $parent)) {
            $null = New-Item -ItemType Directory -Path $parent -Force
        }
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $parent $name) -Force
    }
}

function New-FixtureRepository {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $SrcDir,
        [Parameter(Mandatory)] [string] $DstDir
    )
    if (Test-Path -LiteralPath $DstDir) {
        Remove-Item -LiteralPath $DstDir -Recurse -Force
    }
    $null = New-Item -ItemType Directory -Path $DstDir -Force
    Write-Host "copying fixture repo to $DstDir"
    Copy-FixtureTree -Source $SrcDir -Destination $DstDir

    Write-Host 'init git repository on main'
    & git -C $DstDir init -b main 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host "git init failed in $DstDir"; exit 2 }
    & git -C $DstDir config user.name 'Sy11a Acceptance' 2>&1 | Out-Null
    & git -C $DstDir config user.email 'acceptance@sy11a.local' 2>&1 | Out-Null

    & git -C $DstDir add -A 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host 'git add failed'; exit 2 }
    & git -C $DstDir commit -m 'acceptance: baseline' 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host 'git commit failed'; exit 2 }
}

function Write-GateJson {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $TemplatePath,
        [Parameter(Mandatory)] [string] $DstPath,
        [Parameter(Mandatory)] [string] $RepositoryPath,
        [Parameter(Mandatory)] [string] $BuildTool,
        [Parameter(Mandatory)] [string] $Solution,
        [Parameter(Mandatory)] [string] $EngineVersion
    )
    $repoForJson = $RepositoryPath.Replace('\', '/')
    $text = Get-Content -LiteralPath $TemplatePath -Raw
    $text = $text.Replace('{{REPOSITORY}}', $repoForJson)
    $text = $text.Replace('{{BUILD_TOOL}}', $BuildTool)
    $text = $text.Replace('{{SOLUTION}}', $Solution)
    $text = $text.Replace('{{ENGINE_VERSION}}', $EngineVersion)
    Set-Content -LiteralPath $DstPath -Value $text -Encoding utf8 -NoNewline
}

function Restore-PackagesConfigOnce {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $MsBuildPath,
        [Parameter(Mandatory)] [string] $RepoPath
    )
    Write-Host 'restoring packages.config with msbuild (one-time)'
    # Use the full solution path so the restore runs against the fixture
    # repository regardless of the caller's current directory; the gate is
    # launched from the repository root, but the test/agent runners may
    # invoke this from elsewhere.
    $solutionPath = Join-Path $RepoPath 'Legacy.sln'
    $out = & $MsBuildPath -t:restore -p:RestorePackagesConfig=true $solutionPath 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        Write-Host "packages.config restore failed (exit $LASTEXITCODE): $out"
        exit 2
    }
}

function Get-NewestReport {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string] $ReportsDir,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [System.Collections.Generic.HashSet[string]] $ExistingPaths
    )
    if (-not (Test-Path -LiteralPath $ReportsDir)) { return $null }
    $candidates = @(Get-ChildItem -LiteralPath $ReportsDir -Filter '*-check.json' -ErrorAction SilentlyContinue)
    if ($candidates.Count -eq 0) { return $null }
    $fresh = @($candidates | Where-Object { -not $ExistingPaths.Contains($_.FullName) })
    if ($fresh.Count -eq 0) { return $null }
    $sorted = @($fresh | Sort-Object -Property LastWriteTimeUtc -Descending)
    return $sorted[0].FullName
}

function Invoke-Sy11aLintCheck {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $ToolPath,
        [Parameter(Mandatory)] [string] $RepoPath,
        [Parameter(Mandatory)] [string] $WorkspacePath,
        [Parameter(Mandatory)] [string] $LogPath
    )

    # Snapshot the *-check.json files that already exist so a broken run
    # cannot be mistaken for a PASS by reading the previous case's report.
    $reportsDir = Join-Path $WorkspacePath 'reports'
    $existing = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    if (Test-Path -LiteralPath $reportsDir) {
        @(Get-ChildItem -LiteralPath $reportsDir -Filter '*-check.json' -ErrorAction SilentlyContinue) | ForEach-Object {
            $null = $existing.Add($_.FullName)
        }
    }

    $ec = 0
    $output = ''
    $pushed = $false
    try {
        Push-Location -LiteralPath $RepoPath
        $pushed = $true
        try {
            $output = & $ToolPath check --changed --workspace $WorkspacePath 2>&1 | Out-String
            $ec = [int]$LASTEXITCODE
        } catch {
            $ec = 1
            $output = "tool failed to start: $($_.Exception.Message)"
        }
    } finally {
        if ($pushed) { Pop-Location }
    }
    Set-Content -LiteralPath $LogPath -Value $output -Encoding utf8 -NoNewline
    $reportPath = Get-NewestReport -ReportsDir $reportsDir -ExistingPaths $existing
    return [pscustomobject]@{
        ExitCode   = $ec
        ReportPath = $reportPath
    }
}

# Reads a property of a PSCustomObject (the shape ConvertFrom-Json returns).
# Strict-mode v3+ throws on missing properties; this returns $null instead.
# The PSMemberInfoCollection string indexer is not reliable across runtimes,
# so we filter explicitly.
function Get-FieldValue {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] $Object,
        [Parameter(Mandatory)] [string] $Name
    )
    if ($null -eq $Object) { return $null }
    $prop = $Object.PSObject.Properties | Where-Object -FilterScript { $_.Name -eq $Name } | Select-Object -First 1
    if (-not $prop) { return $null }
    return $prop.Value
}

function Get-NormalisedReportEntry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] $Entry,
        [Parameter(Mandatory)] [bool] $Accepted
    )
    if ($Accepted) {
        $finding = Get-FieldValue $Entry 'finding'
        if (-not $finding) { return $null }
        $id      = Get-FieldValue $finding 'ruleId'
        $path    = Get-FieldValue $finding 'path'
        $message = Get-FieldValue $finding 'message'
    } else {
        if ((Get-FieldValue $Entry 'ruleId')) {
            $id   = Get-FieldValue $Entry 'ruleId'
            $path = Get-FieldValue $Entry 'path'
        } else {
            $id   = Get-FieldValue $Entry 'id'
            $path = Get-FieldValue $Entry 'file'
        }
        $message = Get-FieldValue $Entry 'message'
    }
    return [pscustomobject]@{ Id = $id; File = $path; Message = $message }
}

function Get-ReportEntries {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] $Report,
        [Parameter(Mandatory)] [string] $Category
    )
    $prop = Get-FieldValue $Report $Category
    if (-not $prop) { return @() }
    $list = @($prop)
    if ($Category -eq 'accepted') {
        $result = foreach ($e in $list) {
            $n = Get-NormalisedReportEntry -Entry $e -Accepted $true
            if ($n) { $n }
        }
    } else {
        $result = foreach ($e in $list) {
            Get-NormalisedReportEntry -Entry $e -Accepted $false
        }
    }
    return @($result)
}

function Get-ExpectedEntries {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] $Expected,
        [Parameter(Mandatory)] [string] $Category
    )
    $prop = Get-FieldValue $Expected $Category
    if (-not $prop) { return @() }
    $list = @($prop)
    $result = foreach ($e in $list) {
        $id   = Get-FieldValue $e 'id'
        $file = Get-FieldValue $e 'file'
        $msg  = Get-FieldValue $e 'messageContains'
        [pscustomobject]@{ Id = $id; File = $file; MessageContains = $msg }
    }
    return @($result)
}

function Compare-Category {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] $Report,
        [Parameter(Mandatory)] $Expected,
        [Parameter(Mandatory)] [string] $Category,
        [Parameter(Mandatory)] [string] $Label
    )
    $expList = @(Get-ExpectedEntries -Expected $Expected -Category $Category)
    $repList = @(Get-ReportEntries -Report $Report -Category $Category)

    $used = @{}
    foreach ($exp in $expList) {
        $matched = $false
        for ($i = 0; $i -lt $repList.Count; $i++) {
            if ($used.ContainsKey($i)) { continue }
            $rep = $repList[$i]
            if ($rep.Id -ne $exp.Id) { continue }
            if ($exp.File -and $rep.File -ne $exp.File) { continue }
            if ($exp.MessageContains -and -not ($rep.Message -and $rep.Message.Contains($exp.MessageContains))) { continue }
            $used[$i] = $true
            $matched = $true
            break
        }
        if (-not $matched) {
            $where = if ($exp.File) { " in $($exp.File)" } else { '' }
            $msg   = if ($exp.MessageContains) { " matching '$($exp.MessageContains)'" } else { '' }
            return "$Label expected $($exp.Id)$where$msg, missing in report"
        }
    }
    for ($i = 0; $i -lt $repList.Count; $i++) {
        if ($used.ContainsKey($i)) { continue }
        $rep = $repList[$i]
        $where = if ($rep.File) { " in $($rep.File)" } else { '' }
        return "$Label unexpected $($rep.Id)$where in report"
    }
    return $null
}

function Compare-ReportToExpected {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] $Report,
        [Parameter(Mandatory)] $Expected,
        [Parameter(Mandatory)] [int] $ActualExit
    )

    $expExit = Get-FieldValue $Expected 'exitCode'
    $repExit = Get-FieldValue $Report 'exitCode'
    if ($ActualExit -ne $expExit) {
        return "exit code: expected $expExit, process exited $ActualExit"
    }
    if ($repExit -ne $expExit) {
        return "exit code: expected $expExit, got $repExit"
    }
    if ($repExit -ne $ActualExit) {
        return "report exitCode $repExit but the process exited $ActualExit"
    }

    foreach ($cat in @('failing', 'nearby', 'problems', 'accepted')) {
        $diff = Compare-Category -Report $Report -Expected $Expected -Category $cat -Label $cat
        if ($diff) { return $diff }
    }

    return $null
}

function Write-VerdictYamlForFirstFailure {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string] $VerdictsPath,
        [Parameter(Mandatory)] $FirstFailure
    )
    $rule  = Get-FieldValue $FirstFailure 'ruleId'
    $symbol = Get-FieldValue $FirstFailure 'symbol'
    $hash  = Get-FieldValue $FirstFailure 'bodyHash'
    if (-not $rule -or -not $symbol -or -not $hash) {
        Write-Host 'first failing finding has no symbol or bodyHash; cannot write verdict'
        return 'first failing finding has no symbol or bodyHash; cannot write verdict'
    }
    $approved = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd')
    $content = @'
verdicts:
  - rule: {0}
    symbol: "{1}"
    bodyHash: "{2}"
    reason: acceptance
    approved: {3}
'@ -f $rule, $symbol, $hash, $approved
    Set-Content -LiteralPath $VerdictsPath -Value $content -Encoding utf8 -NoNewline
    return $null
}

function Get-CaseDirectories {
    [CmdletBinding()]
    [OutputType([string[]])]
    param([Parameter(Mandatory)] [string] $CasesRoot)
    $dirs = @(Get-ChildItem -LiteralPath $CasesRoot -Directory -ErrorAction SilentlyContinue | Sort-Object -Property Name)
    return @($dirs | ForEach-Object { $_.Name })
}

function Test-MarkerFileExists {
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)] [string] $RepoPath,
        [Parameter(Mandatory)] [string] $MarkerRelative
    )
    $abs = Join-Path $RepoPath $MarkerRelative
    if (-not (Test-Path -LiteralPath $abs)) {
        return "markerFile '$MarkerRelative' missing after the run"
    }
    return $null
}

function Invoke-Case {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $CaseDirName,
        [Parameter(Mandatory)] [string] $CasesRoot,
        [Parameter(Mandatory)] [string] $RepoPath,
        [Parameter(Mandatory)] [string] $WorkspaceDir,
        [Parameter(Mandatory)] [string] $ToolPath,
        [Parameter(Mandatory)] [string] $LogsDir
    )

    $casePath = Join-Path $CasesRoot $CaseDirName
    $expectedPath = Join-Path $casePath 'expected.json'
    if (-not (Test-Path -LiteralPath $expectedPath)) {
        return [pscustomobject]@{ Pass = $false; Message = "missing expected.json in $CaseDirName" }
    }
    $expected = Get-Content -LiteralPath $expectedPath -Raw | ConvertFrom-Json

    $caseNum = ($CaseDirName -split '-', 2)[0]
    $branchName = "case-$caseNum"

    $wsBannedPath   = Join-Path $WorkspaceDir 'BannedSymbols.txt'
    $wsVerdictsPath = Join-Path $WorkspaceDir 'verdicts.yaml'

    # Save originals
    $savedBanned = $null
    if (Test-Path -LiteralPath $wsBannedPath) {
        $savedBanned = Get-Content -LiteralPath $wsBannedPath -Raw
    }
    $savedVerdicts = $null
    if (Test-Path -LiteralPath $wsVerdictsPath) {
        $savedVerdicts = Get-Content -LiteralPath $wsVerdictsPath -Raw
    }

    $diff = $null

    try {
        # Branch
        & git -C $RepoPath switch -c $branchName main 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            $diff = "git switch -c $branchName failed"
            throw $diff
        }

        # apply/
        $applyDir = Join-Path $casePath 'apply'
        if (Test-Path -LiteralPath $applyDir) {
            Copy-FixtureTree -Source $applyDir -Destination $RepoPath
        }

        # delete.txt
        $deleteFile = Join-Path $casePath 'delete.txt'
        if (Test-Path -LiteralPath $deleteFile) {
            foreach ($line in @(Get-Content -LiteralPath $deleteFile)) {
                $line = $line.Trim()
                if (-not $line) { continue }
                $target = Join-Path $RepoPath $line
                if (Test-Path -LiteralPath $target) {
                    Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
        }

        # case BannedSymbols.txt: a case's own file REPLACES the workspace's
        # for the duration of this case. Without one, the workspace's
        # BannedSymbols.txt stays as it is (the elseif removal branch was a
        # bug: case 05 expects the house rule to fire and it never did).
        $caseBanned = Join-Path $casePath 'BannedSymbols.txt'
        if (Test-Path -LiteralPath $caseBanned) {
            Copy-Item -LiteralPath $caseBanned -Destination $wsBannedPath -Force
        }

        # case verdicts.yaml (pre-supplied; verdictFromFailing writes its own later)
        $caseVerdicts = Join-Path $casePath 'verdicts.yaml'
        if (Test-Path -LiteralPath $caseVerdicts) {
            Copy-Item -LiteralPath $caseVerdicts -Destination $wsVerdictsPath -Force
        }

        $logPath = Join-Path $LogsDir "$caseNum.log"
        $run = Invoke-Sy11aLintCheck -ToolPath $ToolPath -RepoPath $RepoPath -WorkspacePath $WorkspaceDir -LogPath $logPath

        $verdictFromFailing = [bool](Get-FieldValue $expected 'verdictFromFailing')
        $actualExit = $run.ExitCode
        $reportPath = $run.ReportPath

        if ($verdictFromFailing) {
            if (-not $reportPath -or -not (Test-Path -LiteralPath $reportPath)) {
                $diff = 'no report produced before the verdict re-run'
            } else {
                $preReport = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
                $rawFailing = @(Get-FieldValue $preReport 'failing')
                if ($rawFailing.Count -eq 0) {
                    $diff = 'verdictFromFailing but no failing findings in the first report'
                } else {
                    $verdictErr = Write-VerdictYamlForFirstFailure -VerdictsPath $wsVerdictsPath -FirstFailure $rawFailing[0]
                    if ($verdictErr) {
                        $diff = $verdictErr
                    } else {
                        $run2 = Invoke-Sy11aLintCheck -ToolPath $ToolPath -RepoPath $RepoPath -WorkspacePath $WorkspaceDir -LogPath $logPath
                        $actualExit = $run2.ExitCode
                        $reportPath = $run2.ReportPath
                    }
                }
            }
        }

        if (-not $diff) {
            if (-not $reportPath -or -not (Test-Path -LiteralPath $reportPath)) {
                $diff = "no JSON report produced (see logs/$caseNum.log)"
            } else {
                $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
                $diff = Compare-ReportToExpected -Report $report -Expected $expected -ActualExit $actualExit
                if (-not $diff) {
                    $marker = Get-FieldValue $expected 'markerFile'
                    if ($marker) {
                        $markerDiff = Test-MarkerFileExists -RepoPath $RepoPath -MarkerRelative $marker
                        if ($markerDiff) { $diff = $markerDiff }
                    }
                }
            }
        }
    } catch {
        $scriptLine = $_.InvocationInfo.ScriptLineNumber
        $diff = "error: $($_.Exception.Message) (line $scriptLine)"
    } finally {
        # Restore workspace originals
        if ($null -ne $savedBanned) {
            Set-Content -LiteralPath $wsBannedPath -Value $savedBanned -NoNewline -Encoding utf8
        } elseif (Test-Path -LiteralPath $wsBannedPath) {
            Remove-Item -LiteralPath $wsBannedPath -Force
        }
        if ($null -ne $savedVerdicts) {
            Set-Content -LiteralPath $wsVerdictsPath -Value $savedVerdicts -NoNewline -Encoding utf8
        } elseif (Test-Path -LiteralPath $wsVerdictsPath) {
            Remove-Item -LiteralPath $wsVerdictsPath -Force
        }

        # Back to main, clean (preserve packages/), drop the case branch.
        # reset --hard must come before `switch main` (a switch with a dirty
        # tree can fail) and clean afterwards. If any of these fail, stop
        # the whole script with exit 2 so later cases do not run on a
        # dirty tree.
        & git -C $RepoPath reset --hard 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "git reset --hard failed in $RepoPath (case $caseNum); aborting"
            exit 2
        }
        & git -C $RepoPath clean -fdx -e packages 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "git clean failed in $RepoPath (case $caseNum); aborting"
            exit 2
        }
        & git -C $RepoPath switch main 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "git switch main failed in $RepoPath (case $caseNum); aborting"
            exit 2
        }
        & git -C $RepoPath branch -D $branchName 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "git branch -D $branchName failed in $RepoPath (case $caseNum); aborting"
            exit 2
        }
    }

    if ($diff) {
        return [pscustomobject]@{ Pass = $false; Message = $diff }
    }
    return [pscustomobject]@{ Pass = $true; Message = $null }
}

# ----- main -----

Test-VersionFormat -Value $Version
Assert-Prerequisites

Write-Host "work dir: $WorkDir"

$repoDir      = Join-Path $WorkDir 'repo'
$workspaceDir = Join-Path $WorkDir 'workspace'
$toolDir      = Join-Path $WorkDir 'tool'
$logsDir      = Join-Path $WorkDir 'logs'

foreach ($d in @($WorkDir, $repoDir, $workspaceDir, $toolDir, $logsDir)) {
    if (-not (Test-Path -LiteralPath $d)) {
        $null = New-Item -ItemType Directory -Path $d -Force
    }
}

$selector = Resolve-BuildSelector
$toolPath = Resolve-ToolExecutable -ToolDir $toolDir

Install-Sy11aLintTool -ToolDir $toolDir -V $Version

New-FixtureRepository -SrcDir $fixtureRepo -DstDir $repoDir

if (Test-Path -LiteralPath $fixtureBannedPath) {
    Copy-Item -LiteralPath $fixtureBannedPath -Destination (Join-Path $workspaceDir 'BannedSymbols.txt') -Force
}

Write-GateJson `
    -TemplatePath $gateTemplatePath `
    -DstPath (Join-Path $workspaceDir 'gate.json') `
    -RepositoryPath $repoDir `
    -BuildTool $selector.Tool `
    -Solution $selector.Solution `
    -EngineVersion $Version

# Real run only: restore packages.config once. -DryRun builds Sdk.slnf with dotnet, so this doesn't apply.
if (-not $DryRun -and $IsWindows) {
    $msb = Find-MSBuild17
    if ($msb) {
        Restore-PackagesConfigOnce -MsBuildPath $msb -RepoPath $repoDir
    }
}

# Discover cases
$allCases = @(Get-CaseDirectories -CasesRoot $casesRoot)
$passCount = 0
$failCount = 0

foreach ($caseName in $allCases) {
    $caseNum = ($caseName -split '-', 2)[0]

    if ($Case -and -not ($Case -contains $caseNum)) { continue }

    if ($DryRun) {
        $ep = Join-Path (Join-Path $casesRoot $caseName) 'expected.json'
        if (-not (Test-Path -LiteralPath $ep)) { continue }
        $eobj = Get-Content -LiteralPath $ep -Raw | ConvertFrom-Json
        $sdkOnly = [bool](Get-FieldValue $eobj 'sdkOnly')
        if (-not $sdkOnly) { continue }
    }

    # windowsDotnetOnly: cases that only run in the unsandboxed Windows
    # dotnet build (-DryRun on Windows). On Linux the sandbox refuses the
    # case's write first; in the real msbuild run the gate has no
    # compile-time hashes. A missing expected.json keeps today's behaviour.
    $winDotnetOnly = $false
    if ($DryRun) {
        $winDotnetOnly = [bool](Get-FieldValue $eobj 'windowsDotnetOnly')
    } else {
        $ep = Join-Path (Join-Path $casesRoot $caseName) 'expected.json'
        if (Test-Path -LiteralPath $ep) {
            $eobj = Get-Content -LiteralPath $ep -Raw | ConvertFrom-Json
            $winDotnetOnly = [bool](Get-FieldValue $eobj 'windowsDotnetOnly')
        }
    }
    if ($winDotnetOnly -and -not ($DryRun -and $IsWindows)) {
        Write-Host "SKIP $caseNum $caseName`: Windows dotnet run only (-DryRun on Windows)"
        continue
    }

    $result = Invoke-Case `
        -CaseDirName $caseName `
        -CasesRoot $casesRoot `
        -RepoPath $repoDir `
        -WorkspaceDir $workspaceDir `
        -ToolPath $toolPath `
        -LogsDir $logsDir

    if ($result.Pass) {
        Write-Host "PASS $caseNum $caseName"
        $passCount++
    } else {
        Write-Host "FAIL $caseNum $caseName`: $($result.Message)"
        $failCount++
    }
}

Write-Host ("{0} passed, {1} failed" -f $passCount, $failCount)

if ($failCount -gt 0) { exit 1 }
exit 0
