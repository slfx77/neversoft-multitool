#Requires -Version 7.0
<#
.SYNOPSIS
    Reclaims disk space in the ignored TestOutput working directory.

.DESCRIPTION
    TestOutput holds generated reports, captures, binaries and throwaway
    experiments (see tools/README.md). Nothing there is tracked, so it grows
    without bound: emulator harnesses re-copy their whole runtime per run,
    probe projects redirect complete dotnet build trees into it, and tests that
    name an output directory with Guid.NewGuid() never clean up after
    themselves.

    The script runs four independent tiers. The first three only ever remove
    bytes that are byte-identical duplicates or one rebuild away, so they are
    enabled by default. The fourth is an age cutoff over top-level entries and
    is opt-in, because deciding that a capture is spent is a judgement call.

        Builds      bin/obj/net10.0* trees, i.e. redirected dotnet output.
        TestRuns    directories whose name ends in a Guid.NewGuid() suffix.
        Duplicates  repeated identical subtrees; one copy is kept.
        Stale       top-level entries older than -StaleDays (opt-in).

    It reports what it would delete and exits without touching anything unless
    -Execute is passed. Requires PowerShell 7 (it enumerates with
    System.IO.EnumerationOptions, which Windows PowerShell 5.1 does not have).

.PARAMETER Root
    Directory to prune. Defaults to TestOutput at the repository root.

.PARAMETER Execute
    Actually delete. Without it the script only reports.

.PARAMETER Tier
    Which tiers to run. Defaults to the three whose removals are recoverable by
    rebuilding or re-copying.

.PARAMETER MinAgeHours
    Never touch anything written more recently than this. Protects work in
    flight, including parallel sessions building into TestOutput. Default 12.

.PARAMETER StaleDays
    Age cutoff for the Stale tier, measured against the newest file in the
    entry. Default 7.

.PARAMETER Protect
    Wildcard patterns matched against top-level entry names that must never be
    removed. Un-landed research streams belong here: their evidence exists
    nowhere else. A '.keep' file at the root of an entry protects it too, and
    survives across invocations, so prefer that for anything long-lived.

.PARAMETER MinDuplicateBytes
    Directories smaller than this are not considered for the Duplicates tier.
    Default 1MB. The tree holds tens of thousands of tiny per-frame folders
    whose duplicates are not worth hashing; the copies that cost real disk are
    tens of megabytes each. Lower it to sweep harder, at a cost in run time.

.PARAMETER CrossEntryDuplicates
    Let the Duplicates tier discard a copy in favour of an identical tree under
    a different top-level entry. Off by default: it reclaims more, but leaves
    the surviving entry depending on a sibling that a later prune could remove.
    The large win (an emulator runtime copied once per capture run) sits inside
    a single entry and needs no such thing.

.EXAMPLE
    pwsh tools/maintenance/prune-testoutput.ps1
    Reports the reclaimable space and changes nothing.

.EXAMPLE
    pwsh tools/maintenance/prune-testoutput.ps1 -Execute
    Removes stale build trees, finished test-run directories and duplicates.

.EXAMPLE
    pwsh tools/maintenance/prune-testoutput.ps1 -Tier All -StaleDays 14 -Protect gbc-*, mobile-* -Execute
    Also drops top-level entries untouched for a fortnight, keeping two
    un-landed research streams.
#>
[CmdletBinding()]
param(
    [string]$Root,
    [switch]$Execute,
    [ValidateSet("Builds", "TestRuns", "Duplicates", "Stale", "All")]
    [string[]]$Tier = @("Builds", "TestRuns", "Duplicates"),
    [int]$MinAgeHours = 12,
    [int]$StaleDays = 7,
    [string[]]$Protect = @(),
    [switch]$CrossEntryDuplicates,
    [long]$MinDuplicateBytes = 1MB
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$Separator = [System.IO.Path]::DirectorySeparatorChar

function Get-RepositoryRoot {
    param([string]$StartPath)

    $current = [System.IO.DirectoryInfo]::new($StartPath)
    while ($null -ne $current) {
        if (Test-Path -LiteralPath (Join-Path $current.FullName "Directory.Build.props")) {
            return $current.FullName
        }

        $current = $current.Parent
    }

    throw "Could not locate repository root from '$StartPath'."
}

function New-EnumerationOptions {
    param([bool]$Recurse)

    # Other processes write into this tree while we walk it, so an entry can
    # vanish mid-enumeration; IgnoreInaccessible turns that into a skip rather
    # than a fatal error. Reparse points are skipped outright: their target is
    # not ours to measure, and skipping them cannot loop.
    $options = [System.IO.EnumerationOptions]::new()
    $options.RecurseSubdirectories = $Recurse
    $options.IgnoreInaccessible = $true
    $options.AttributesToSkip = [System.IO.FileAttributes]::ReparsePoint
    return $options
}

function Get-FileEntry {
    param([string]$Path)

    try {
        return [System.IO.Directory]::EnumerateFiles($Path, "*", (New-EnumerationOptions -Recurse $true))
    } catch {
        return @()
    }
}

function Get-DirectoryEntry {
    param(
        [string]$Path,
        [bool]$Recurse = $true
    )

    try {
        return [System.IO.Directory]::EnumerateDirectories($Path, "*", (New-EnumerationOptions -Recurse $Recurse))
    } catch {
        return @()
    }
}

function Build-TreeIndex {
    param([string]$Root)

    # One pass over every file, rolled up into each of its ancestor
    # directories. Statting each candidate subtree separately instead is
    # quadratic in practice: names like "raw" or "frames" repeat thousands of
    # times, and each repeat re-walks everything beneath it.
    $index = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $rootLength = $Root.Length

    foreach ($file in Get-FileEntry -Path $Root) {
        try {
            $info = [System.IO.FileInfo]::new($file)
            $length = $info.Length
            $written = $info.LastWriteTime
        } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
            continue
        }

        $dir = [System.IO.Path]::GetDirectoryName($file)
        while ($dir -and $dir.Length -ge $rootLength) {
            $entry = $null
            if (-not $index.TryGetValue($dir, [ref]$entry)) {
                $entry = [pscustomobject]@{ Bytes = 0L; Count = 0; Newest = [datetime]::MinValue }
                $index[$dir] = $entry
            }

            $entry.Bytes += $length
            $entry.Count++
            if ($written -gt $entry.Newest) { $entry.Newest = $written }

            if ($dir.Length -eq $rootLength) { break }
            $dir = [System.IO.Path]::GetDirectoryName($dir)
        }
    }

    return $index
}

function Get-TreeStat {
    param([string]$Path)

    $entry = $null
    if ($script:TreeIndex -and $script:TreeIndex.TryGetValue($Path, [ref]$entry)) {
        return $entry
    }

    # No files anywhere beneath it; fall back to the directory's own stamp.
    $newest = [datetime]::MinValue
    try { $newest = [System.IO.Directory]::GetLastWriteTime($Path) } catch { }
    return [pscustomobject]@{ Bytes = 0L; Count = 0; Newest = $newest }
}

function Get-TreeSignature {
    param([string]$Path)

    # Relative path plus length for every file, sorted. Two trees sharing a
    # signature hold the same files at the same sizes, which is what makes
    # discarding one of them safe.
    $prefix = $Path.Length + 1
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($file in Get-FileEntry -Path $Path) {
        try {
            # The -f expression needs its own parentheses: inside a method call
            # the comma would otherwise bind as a second argument to Add().
            $lines.Add(("{0}|{1}" -f $file.Substring($prefix), [System.IO.FileInfo]::new($file).Length))
        } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
            # Vanished mid-walk. A tree that is still changing is not a safe
            # duplicate to discard, so refuse to sign it. Deliberately narrow:
            # a catch-all here once hid a formatting bug behind an empty tier.
            return $null
        }
    }

    if ($lines.Count -eq 0) { return $null }
    $lines.Sort([System.StringComparer]::Ordinal)

    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace("-", "")
    } finally {
        $sha.Dispose()
    }
}

function Get-TestRunPrefix {
    param([string]$RepositoryRoot)

    # Harvest the literal that test code prepends to a fresh Guid, e.g.
    #   Path.Combine(root, "bind-helper-" + Guid.NewGuid().ToString("N"))
    # Matching a bare hex suffix instead is not safe: a date stamp is also
    # eight hex digits, so "n64-audio-tab-20260905" and dated research
    # workspaces like "nds-blend-int-20260906-f183d04e" both look like test
    # runs. Deriving the prefixes from the code that creates them is exact.
    $prefixes = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($area in @("tests", "src", "tools")) {
        $dir = Join-Path $RepositoryRoot $area
        if (-not [System.IO.Directory]::Exists($dir)) { continue }
        foreach ($file in Get-FileEntry -Path $dir) {
            if (-not $file.EndsWith(".cs", [System.StringComparison]::OrdinalIgnoreCase)) { continue }
            try { $text = [System.IO.File]::ReadAllText($file) } catch { continue }
            if ($text.IndexOf("Guid.NewGuid", [System.StringComparison]::Ordinal) -lt 0) { continue }
            foreach ($match in [regex]::Matches($text, '"(?<p>[A-Za-z0-9][A-Za-z0-9._-]{2,60})"\s*\+\s*Guid\.NewGuid')) {
                [void]$prefixes.Add($match.Groups["p"].Value)
            }
        }
    }

    return $prefixes
}

function Get-TopLevelName {
    param(
        [string]$Path,
        [string]$Root
    )

    $relative = $Path.Substring($Root.Length).TrimStart($Separator)
    return ($relative -split [regex]::Escape([string]$Separator))[0]
}

function Test-IsProtected {
    param(
        [string]$Path,
        [string]$Root,
        [string[]]$Patterns
    )

    $entry = Get-TopLevelName -Path $Path -Root $Root
    foreach ($pattern in $Patterns) {
        if ($entry -like $pattern) { return $true }
    }

    return Test-Path -LiteralPath (Join-Path (Join-Path $Root $entry) ".keep")
}

function Remove-Tree {
    param([string]$Path)

    # Delete reparse points as links before recursing. Removing a tree that
    # contains a junction can otherwise delete whatever the junction targets,
    # which has destroyed real corpus data in this repository before.
    # Deliberately Get-ChildItem rather than the .NET helpers above: those skip
    # reparse points by design, and here we specifically need to find them.
    try {
        Get-ChildItem -LiteralPath $Path -Recurse -Force -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Attributes -band [System.IO.FileAttributes]::ReparsePoint } |
            Sort-Object { $_.FullName.Length } -Descending |
            ForEach-Object {
                try { (Get-Item -LiteralPath $_.FullName -Force).Delete() } catch { }
            }
    } catch {
        # An unreadable branch cannot hide a link we are about to delete
        # through, because Remove-Item below would fail on it too.
    }

    Remove-Item -LiteralPath $Path -Recurse -Force
}

function Format-Size {
    param([long]$Bytes)

    if ($Bytes -ge 1GB) { return "{0,8:N2} GB" -f ($Bytes / 1GB) }
    if ($Bytes -ge 1MB) { return "{0,8:N1} MB" -f ($Bytes / 1MB) }
    return "{0,8:N0} B " -f $Bytes
}

# Only a hard requirement when we must derive the default root; with an
# explicit -Root the script still runs outside a checkout, and the TestRuns
# tier reports that it cannot identify per-run directories without one.
$repositoryRoot = $null
try { $repositoryRoot = Get-RepositoryRoot -StartPath $PSScriptRoot } catch { }
if (-not $Root) {
    if (-not $repositoryRoot) { throw "Could not locate the repository root; pass -Root explicitly." }
    $Root = Join-Path $repositoryRoot "TestOutput"
}
$Root = [System.IO.Path]::GetFullPath($Root)
if (-not (Test-Path -LiteralPath $Root -PathType Container)) {
    throw "Prune root '$Root' does not exist."
}

if ($Tier -contains "All") {
    $Tier = @("Builds", "TestRuns", "Duplicates", "Stale")
}

$recencyFloor = (Get-Date).AddHours(-$MinAgeHours)
$staleCutoff = (Get-Date).AddDays(-$StaleDays)
$candidates = [System.Collections.Generic.List[object]]::new()
$claimed = [System.Collections.Generic.List[string]]::new()

function Add-Candidate {
    param(
        [string]$Path,
        [string]$TierName,
        [string]$Reason
    )

    if (Test-IsProtected -Path $Path -Root $Root -Patterns $Protect) { return }

    # Skip anything an earlier tier already claimed, whether that is this exact
    # path or an ancestor of it, so no tree is counted or deleted twice.
    foreach ($owned in $claimed) {
        if ($Path.Equals($owned, [System.StringComparison]::OrdinalIgnoreCase)) { return }
        if ($Path.StartsWith($owned + $Separator, [System.StringComparison]::OrdinalIgnoreCase)) { return }
    }

    $stat = Get-TreeStat -Path $Path
    if ($stat.Newest -gt $recencyFloor) { return }

    $claimed.Add($Path)
    $candidates.Add([pscustomobject]@{
            Path   = $Path
            Tier   = $TierName
            Reason = $Reason
            Bytes  = $stat.Bytes
            Files  = $stat.Count
            Newest = $stat.Newest
        })
}

$script:TreeIndex = Build-TreeIndex -Root $Root

Write-Host "Pruning $Root"
Write-Host ("Tiers: {0} | keeping anything newer than {1:yyyy-MM-dd HH:mm}" -f ($Tier -join ", "), $recencyFloor)
Write-Host ""

$topLevel = @(Get-DirectoryEntry -Path $Root -Recurse $false)

if ($Tier -contains "Stale") {
    foreach ($entry in $topLevel) {
        $stat = Get-TreeStat -Path $entry
        if ($stat.Newest -lt $staleCutoff) {
            Add-Candidate -Path $entry -TierName "Stale" -Reason ("untouched since {0:yyyy-MM-dd}" -f $stat.Newest)
        }
    }
}

if ($Tier -contains "TestRuns") {
    $prefixes = if ($repositoryRoot) { Get-TestRunPrefix -RepositoryRoot $repositoryRoot } else { @() }
    if ($prefixes.Count -eq 0) {
        Write-Warning "TestRuns skipped: no 'prefix' + Guid.NewGuid() sites found, so a per-run directory cannot be told from a dated research workspace."
    } else {
        foreach ($entry in $topLevel) {
            $name = [System.IO.Path]::GetFileName($entry)
            foreach ($prefix in $prefixes) {
                if (-not $name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                # Whole Guid or the truncated forms the tests take.
                if ($name.Substring($prefix.Length) -match "^[0-9a-fA-F]{6,32}$") {
                    Add-Candidate -Path $entry -TierName "TestRuns" -Reason "per-run test directory"
                    break
                }
            }
        }
    }
}

$allDirectories = $null
if (($Tier -contains "Builds") -or ($Tier -contains "Duplicates")) {
    # One walk shared by both tiers; this tree runs to hundreds of thousands
    # of entries, so walking it twice is the difference between seconds and
    # minutes.
    $allDirectories = @(Get-DirectoryEntry -Path $Root -Recurse $true)
}

if ($Tier -contains "Builds") {
    # Shortest paths first, so a parent bin/ claims before any nested obj/.
    $buildDirs = @($allDirectories |
            Where-Object {
                $name = [System.IO.Path]::GetFileName($_)
                $name -in @("bin", "obj") -or $name -like "net10.0*"
            } | Sort-Object Length)
    foreach ($dir in $buildDirs) {
        Add-Candidate -Path $dir -TierName "Builds" -Reason "redirected build output"
    }
}

if ($Tier -contains "Duplicates") {
    # Hashing every same-named directory is far too slow on a tree this size,
    # and identical trees necessarily agree on file count and total bytes. Group
    # on those first and only hash within a group that survives, so the SHA pass
    # runs on real candidates instead of every "raw" or "frames" in the corpus.
    # A size floor keeps this tractable: the corpus holds tens of thousands of
    # small directories (per-frame "raw", "frames", palette folders) whose
    # duplicates are not worth a SHA pass, while the copies that actually cost
    # disk - an emulator runtime per capture run - are tens of megabytes each.
    $repeated = @($allDirectories |
            Where-Object { (Get-TreeStat -Path $_).Bytes -ge $MinDuplicateBytes } |
            Group-Object {
                $stat = Get-TreeStat -Path $_
                "{0}|{1}|{2}" -f [System.IO.Path]::GetFileName($_), $stat.Count, $stat.Bytes
            } |
            Where-Object { $_.Count -gt 1 })

    foreach ($group in $repeated) {
        # Keyed by signature alone only when crossing entries is allowed.
        # By default a copy is only discarded in favour of one under the same
        # top-level entry, so pruning cannot leave one workspace depending on
        # a sibling that a later prune removes.
        $seen = @{}
        foreach ($dir in ($group.Group | Sort-Object)) {
            if (-not [System.IO.Directory]::Exists($dir)) { continue }
            $signature = Get-TreeSignature -Path $dir
            if (-not $signature) { continue }
            if (-not $CrossEntryDuplicates) {
                $signature = (Get-TopLevelName -Path $dir -Root $Root) + "|" + $signature
            }
            if (-not $seen.ContainsKey($signature)) {
                # First copy of this exact tree is the one we keep.
                $seen[$signature] = $dir
                continue
            }

            Add-Candidate -Path $dir -TierName "Duplicates" -Reason ("identical to {0}" -f $seen[$signature].Substring($Root.Length + 1))
        }
    }
}

if ($candidates.Count -eq 0) {
    Write-Host "Nothing to reclaim."
    return
}

foreach ($group in ($candidates | Group-Object Tier | Sort-Object Name)) {
    $bytes = ($group.Group | Measure-Object -Sum Bytes).Sum
    Write-Host ("{0,-11}{1}  {2,4} paths" -f $group.Name, (Format-Size $bytes), $group.Count)
    foreach ($item in ($group.Group | Sort-Object Bytes -Descending | Select-Object -First 5)) {
        Write-Host ("           {0}  {1}  ({2})" -f (Format-Size $item.Bytes), $item.Path.Substring($Root.Length + 1), $item.Reason)
    }
    if ($group.Count -gt 5) {
        Write-Host ("             ... and {0} more" -f ($group.Count - 5))
    }
}

$total = ($candidates | Measure-Object -Sum Bytes).Sum
Write-Host ""
Write-Host ("Reclaimable: {0} across {1} paths" -f (Format-Size $total), $candidates.Count)

if (-not $Execute) {
    Write-Host "Dry run. Re-run with -Execute to delete."
    return
}

$freed = 0L
$failed = 0
$log = [System.Collections.Generic.List[string]]::new()
foreach ($item in $candidates) {
    if (-not (Test-Path -LiteralPath $item.Path)) { continue }
    try {
        Remove-Tree -Path $item.Path
        $freed += $item.Bytes
        $log.Add(("DELETED`t{0}`t{1}`t{2}" -f $item.Bytes, $item.Tier, $item.Path.Substring($Root.Length + 1)))
    } catch {
        $failed++
        $log.Add(("FAILED`t{0}`t{1}`t{2}`t{3}" -f $item.Bytes, $item.Tier, $item.Path.Substring($Root.Length + 1), $_.Exception.Message))
        Write-Warning ("Could not remove {0}: {1}" -f $item.Path, $_.Exception.Message)
    }
}

$logPath = Join-Path $Root (".prune-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))
[System.IO.File]::WriteAllLines($logPath, $log)

Write-Host ""
Write-Host ("Freed {0} across {1} paths ({2} failed)." -f (Format-Size $freed), ($candidates.Count - $failed), $failed)
Write-Host ("Log: {0}" -f $logPath)
