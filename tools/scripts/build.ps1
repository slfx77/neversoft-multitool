<#
.SYNOPSIS
    Memory-bounded, machine-serialized wrapper around `dotnet build`.

.DESCRIPTION
    STATUS (2026-09-05): works around an SDK-level defect that makes concurrent .NET builds
    exhaust this machine. Measured in Xbox360MemoryCarver: VBCSCompiler at 14.29 GB private
    off a single project, the machine at 0 GB free of 31.7 GB, and builds taking 30+ minutes
    against documented times of ~25 s / ~2:40.

    ROOT CAUSE - the compiler's GC mode, not its live memory, and NOT the analyzers.
    Both <sdk>/Roslyn/bincore/VBCSCompiler.runtimeconfig.json AND csc.runtimeconfig.json ship
    "System.GC.Server": true. Server GC allocates one heap PER LOGICAL CORE (20 on this box)
    and deliberately retains segments rather than returning them to the OS. Proof it is
    retained heap and not live objects: `dotnet build-server shutdown` took the machine from
    0 GB free to 8.04 GB instantly.

    THIS IS MACHINE-WIDE, NOT REPO-WIDE. VBCSCompiler is ONE persistent server shared by every
    session AND every repository on the machine, so builds of unrelated repos accumulate into
    the same process. That is why the lock below is machine-scoped and why this script is
    deployed identically to every .NET repo here.

    VERIFIED (probe app whose runtimeconfig matches csc's shape, reading GCSettings.IsServerGC):
    DOTNET_gcServer=0 OVERRIDES the baked-in runtimeconfig setting.
      no env var        -> IsServerGC=True
      DOTNET_gcServer=0 -> IsServerGC=False
    Because csc carries the same setting, UseSharedCompilation=false does NOT escape Server GC
    on its own - it relocates the retention into a per-build csc (one measured at 10.66 GB).
    The GC env var is what bounds memory; isolation only decides WHICH process holds it.
    Measured with both, PID-attributed: peak compiler footprint 0.71 GB against 10.66 GB WS /
    12.92 GB private before, nothing resident afterwards, incremental build under 10 s.

    THE RACE: the compiler server is shared, so its GC mode is fixed by whichever session
    spawns it FIRST. Setting DOTNET_gcServer=0 correctly and still attaching to someone else's
    Server-GC server was observed directly. This script therefore does not assume it wins: it
    inspects the running server and, if it finds a foreign one it must not disturb, falls back
    to isolated compilation so this build's memory is bounded regardless.

    SCOPE - the GC env vars are set on THIS PROCESS ONLY and inherited by the build.
    Do NOT promote them to user or machine scope. Because the env var overrides runtimeconfig
    (proven above), a global value would silently override any project that deliberately sets
    ServerGarbageCollection=true for large-heap work - Xbox360MemoryCarver does exactly that
    for multi-GB dump analysis.

.PARAMETER MaxNodes
    MSBuild parallelism. Default 4. MSBuild otherwise starts one node per logical core, which
    multiplies peak memory for very little wall clock on a small or mostly-linear project graph.

.PARAMETER Isolated
    Force -p:UseSharedCompilation=false. Normally decided automatically (see .DESCRIPTION).

.PARAMETER Shared
    Force the shared compiler server even if a foreign one is running. Faster when you know you
    are alone on the machine, because analyzer assemblies load once per build rather than once
    per project per TFM.

.PARAMETER ServerBudgetGB
    Retire an IDLE oversized compiler server before building. Default 2. A server busy serving
    another session's build is never touched. 0 disables.

.PARAMETER ShutdownAfter
    Run `dotnet build-server shutdown` afterwards, returning all compiler memory. Courteous on
    the last build of a session.

.PARAMETER TimeoutMinutes
    How long to wait for the machine-wide build lock. Default 90.

.PARAMETER DryRun
    Print the decisions and the exact dotnet command line, then exit without building.

.PARAMETER Property
    MSBuild properties WITHOUT the -p: prefix, e.g. -Property SkipAnalyzers=true. Use this
    rather than passing -p:... yourself: PowerShell parses a bare -p:Foo=bar as its own
    parameter named "p" and rejects it as ambiguous with -ProgressAction/-PipelineVariable,
    and after a `--` separator it splits the token into "-p:" and "Foo=bar". Both were
    observed in testing; this parameter makes the common case impossible to get wrong.

.PARAMETER BuildArgs
    Extra MSBuild switches appended to the command line. Switches only: the command line
    already names the build target, so passing a project or solution path here fails with
    MSB1008 ("Only one project can be specified"). Anything beginning with -p: must be
    QUOTED to survive PowerShell's parameter binder - prefer -Property, which handles it.

.EXAMPLE
    tools\scripts\build.ps1
    tools\scripts\build.ps1 -ShutdownAfter
    tools\scripts\build.ps1 -Property SkipAnalyzers=true
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [int]$MaxNodes = 4,
    [switch]$Isolated,
    [switch]$Shared,
    [double]$ServerBudgetGB = 2,
    [switch]$ShutdownAfter,
    [int]$TimeoutMinutes = 90,
    [switch]$DryRun,
    [string[]]$Property,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$BuildArgs
)

$ErrorActionPreference = 'Stop'
if ($Isolated -and $Shared) { throw "-Isolated and -Shared are mutually exclusive." }
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

# Repo-specific default arguments. Keep this to ONE reviewable line so the rest of the script
# stays byte-identical across repos and cannot drift.
$FastPathArgs = @()

# Machine-wide: the resource being protected is the single shared compiler server and this
# machine's RAM, neither of which is per-repo. Every repo's copy MUST use this same name.
$mutexName = 'Global\DotnetSharedCompilerBuild'

function Get-CompilerServer {
    Get-Process -Name VBCSCompiler -ErrorAction SilentlyContinue
}

function Test-ForeignBuildInFlight {
    $rows = @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='MSBuild.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match '\bbuild\b' -and $_.ProcessId -ne $PID -and $_.ParentProcessId -ne $PID })
    return ($rows.Count -gt 0)
}

# Build the solution if there is exactly one at the root; otherwise let dotnet resolve the
# directory, which fails loudly on ambiguity rather than silently building the wrong thing.
$sln = @(Get-ChildItem -Path $repoRoot -File | Where-Object { $_.Extension -in '.slnx', '.sln' })
$target = if ($sln.Count -eq 1) { $sln[0].FullName } else { $repoRoot }

$mutex = New-Object System.Threading.Mutex($false, $mutexName)
$held = $false

try {
    Write-Host "Waiting for machine-wide build lock..." -ForegroundColor DarkGray
    try {
        $held = $mutex.WaitOne([TimeSpan]::FromMinutes($TimeoutMinutes))
    } catch [System.Threading.AbandonedMutexException] {
        $held = $true   # previous holder died mid-build; the lock is ours, nothing to repair
    }
    if (-not $held) { throw "Timed out after $TimeoutMinutes min waiting for the build lock." }

    $useIsolated = $false
    $server = Get-CompilerServer
    $serverGb = if ($server) { [math]::Round((($server | Measure-Object WorkingSet64 -Sum).Sum / 1GB), 2) } else { 0 }

    if ($Isolated) {
        $useIsolated = $true
        Write-Host "Isolated compilation (forced)." -ForegroundColor DarkGray
    }
    elseif ($Shared) {
        Write-Host "Shared compiler server (forced); its GC mode is whatever spawned it." -ForegroundColor Yellow
    }
    elseif ($server) {
        if (Test-ForeignBuildInFlight) {
            $useIsolated = $true
            Write-Host "Foreign compiler server ($serverGb GB) with a build in flight - using isolated compilation so this build cannot feed it." -ForegroundColor Yellow
        }
        elseif ($ServerBudgetGB -gt 0 -and $serverGb -gt $ServerBudgetGB) {
            Write-Host "Idle compiler server at $serverGb GB (budget $ServerBudgetGB GB) - retiring it so ours spawns under workstation GC." -ForegroundColor Yellow
            & dotnet build-server shutdown *> $null
            Start-Sleep -Seconds 2
        }
        else {
            Write-Host "Reusing idle compiler server ($serverGb GB)." -ForegroundColor DarkGray
        }
    }

    # Inherited by MSBuild -> csc/VBCSCompiler. Process-scoped on purpose (see .DESCRIPTION).
    $env:DOTNET_gcServer = '0'
    $env:DOTNET_GCConserveMemory = '5'
    $env:MSBUILDDISABLENODEREUSE = '1'

    $argList = @('build', $target, '-c', 'Release', "-m:$MaxNodes", '-nodeReuse:false')
    if ($FastPathArgs) { $argList += $FastPathArgs }
    if ($useIsolated)  { $argList += '-p:UseSharedCompilation=false' }
    if ($Property)     { $argList += ($Property | ForEach-Object { "-p:$_" }) }
    if ($BuildArgs)    { $argList += ($BuildArgs | Where-Object { $_ -ne '--' }) }

    Write-Host "dotnet $($argList -join ' ')" -ForegroundColor Cyan
    if ($DryRun) { Write-Host "(dry run - not building)" -ForegroundColor DarkGray; exit 0 }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    & dotnet $argList
    $exit = $LASTEXITCODE
    $sw.Stop()

    $after = Get-CompilerServer
    $afterGb = if ($after) { [math]::Round((($after | Measure-Object WorkingSet64 -Sum).Sum / 1GB), 2) } else { 0 }
    Write-Host ("Build finished in {0:n1} min (exit {1}); compiler server now {2} GB." -f $sw.Elapsed.TotalMinutes, $exit, $afterGb) -ForegroundColor DarkGray

    if ($ShutdownAfter) {
        & dotnet build-server shutdown *> $null
        Write-Host "Compiler server shut down." -ForegroundColor DarkGray
    }
    exit $exit
}
finally {
    if ($held) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
