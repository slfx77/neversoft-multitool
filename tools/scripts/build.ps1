<#
.SYNOPSIS Builds an application through its pinned shared build coordinator.
.DESCRIPTION Install this entry point as tools/scripts/build.ps1 in a consumer.
Bethesda retains its tests-only and isolated defaults; Full includes its GUI targets.
AnalyzerProfile defaults to Development; pack/publish require Full. SkipAnalyzers selects Fast.
CompilerParallel controls compiler/analyzer concurrency; omitted preserves the compiler default.
Property accepts MSBuild properties without the -p: prefix. DryRun is observational.
Windows admission uses current commit headroom; an explicit physical floor remains available.
Other hosts use physical memory.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('build', 'test', 'pack', 'publish', 'restore')][string]$Action = 'build',
    [string]$Project,
    [string]$Framework,
    [string]$Configuration = 'Release',
    [ValidateSet('Development', 'Full', 'Fast')][string]$AnalyzerProfile,
    [switch]$SkipAnalyzers,
    [Nullable[bool]]$CompilerParallel = $null,
    [int]$MaxNodes = 0,
    [int]$MaxConcurrentBuilds = 2,
    [double]$CompilerHeapCapGB = 0,
    [double]$MinFreeGB = $(if ($IsWindows) { 0 } else { 4 }),
    [double]$MinCommitHeadroomGB = 4,
    [switch]$Full,
    [switch]$Isolated,
    [switch]$Shared,
    [double]$ServerBudgetGB = 2,
    [switch]$ShutdownAfter,
    [int]$TimeoutMinutes = 90,
    [string]$MultitoolBuildSessionId,
    [switch]$DryRun,
    [string[]]$Property,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$BuildArgs
)
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$taskModule = Join-Path $taskRoot 'shared/Multitool.Shared/tools/scripts/Multitool.Build.psm1'
if (-not (Test-Path -LiteralPath $taskModule)) {
    throw 'The pinned shared build coordinator is missing. Initialize the recorded submodule before building.'
}
Import-Module $taskModule -Force
$taskProfile = if (Test-Path -LiteralPath (Join-Path $taskRoot 'src/BethesdaMultitool/BethesdaMultitool.csproj')) { 'Bethesda' }
    elseif (Test-Path -LiteralPath (Join-Path $taskRoot 'src/CorpusTool/CorpusTool.csproj')) { 'Corpus' }
    else { 'Application' }
exit (Invoke-MultitoolBuild -RepoRoot $taskRoot -Profile $taskProfile @PSBoundParameters)
