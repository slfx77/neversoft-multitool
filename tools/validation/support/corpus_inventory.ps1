#requires -Version 7.0
<#
.SYNOPSIS
Records a bounded, read-only metadata inventory of every non-GBA build.
.DESCRIPTION
Writes manifest.jsonl and summary.json in a new leaf below the repository's
TestOutput directory. Each manifest row contains a source-relative path using
forward slashes, length in bytes, and lastWriteTimeUtc (ISO 8601). Rows use
ordinal path ordering, UTF-8 without BOM, and LF line endings.

Only immediate child directories whose names contain a standalone GBA token
are excluded. Their names are recorded without enumerating their contents.
All files in other build directories are included, without extension filters;
files directly inside Source are included and counted separately.

On Windows, metadata access uses internal extended-length paths to preserve
literal trailing spaces and dots in enumerated names. Source/OutputDirectory
must use ordinary paths: externally supplied device/extended paths and root
path components ending in a space or dot are rejected before filesystem IO.
Manifest paths never contain an extended-length prefix.

Included reparse points, reparse ancestors, inaccessible metadata/directories,
and resource-limit violations fail the run. A failure after output creation
leaves failure.json and any partial artifacts for diagnosis. A valid summary.json
with complete=true and no failure.json marks success. Output leaves are never
reused or deleted. An explicitly
specified output parent must already exist.

This is not a filesystem-atomic snapshot. Keep Source quiescent while running.
The manifest SHA-256 identifies the metadata artifact, not source contents;
source payloads are never opened, and their readability is not verified.
.EXAMPLE
pwsh -NoProfile -File tools/validation/support/corpus_inventory.ps1
.EXAMPLE
pwsh -NoProfile -File tools/validation/support/corpus_inventory.ps1 -Source TestOutput/my-fixture/Builds -OutputDirectory TestOutput/my-inventory
.EXAMPLE
pwsh -NoProfile -File tools/validation/support/corpus_inventory_selftest.ps1
#>
[CmdletBinding()]
param(
    [string]$Source = (Join-Path $PSScriptRoot '../../../Sample/Builds'),
    [string]$OutputDirectory,
    [ValidateRange(1, 100000000)] [long]$MaxFiles = 2000000,
    [ValidateRange(1, 10000000)] [long]$MaxDirectories = 200000,
    [ValidateRange(1, 256)] [int]$MaxDepth = 128
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$pathComparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
$invariant = [Globalization.CultureInfo]::InvariantCulture
$utf8 = [Text.UTF8Encoding]::new($false)
$startedUtc = [DateTime]::UtcNow.ToString('O', $invariant)

function Get-FullInventoryPath([string]$Path) {
    if ($IsWindows) { Assert-InventoryOrdinaryWindowsPath $Path }
    $fullPath = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Path, $PWD.Path))
    if ($IsWindows) { Assert-InventoryOrdinaryWindowsPath $fullPath }
    return $fullPath
}

function Assert-InventoryOrdinaryWindowsPath([string]$Path) {
    $windowsPath = $Path.Replace('/', '\')
    foreach ($prefix in @('\\?\', '\\.\', '\??\', '\\??\')) {
        if ($windowsPath.StartsWith($prefix, [StringComparison]::Ordinal)) {
            throw "Externally supplied Windows device/extended paths are not allowed: $Path"
        }
    }
    # Check before GetFullPath can trim ordinary Win32 path components.
    # Literal '.' and '..' remain valid relative navigation components.
    foreach ($component in $windowsPath.Split('\')) {
        if ($component -ne '.' -and $component -ne '..' -and
            ($component.EndsWith(' ') -or $component.EndsWith('.'))) {
            throw "Source/OutputDirectory root path components must not end in a space or dot: $Path"
        }
    }
}

function Get-InventoryIoPath([string]$Path) {
    if (-not $IsWindows) { return $Path }
    # Only called with validated ordinary roots or names obtained directly
    # from enumeration. Never feed this form back into containment checks.
    $windowsPath = $Path.Replace('/', '\')
    if ($windowsPath.StartsWith('\\', [StringComparison]::Ordinal)) {
        return '\\?\UNC\' + $windowsPath.Substring(2)
    }
    return '\\?\' + $windowsPath
}

function Test-InventoryDescendant([string]$Path, [string]$Parent) {
    $prefix = $Parent
    if (-not [IO.Path]::EndsInDirectorySeparator($prefix)) { $prefix += [IO.Path]::DirectorySeparatorChar }
    return $Path.StartsWith($prefix, $pathComparison)
}

function Assert-InventoryDirectory([string]$Path) {
    # Unlike Test-Path/Directory.Exists, GetAttributes does not hide access errors.
    $attributes = [IO.File]::GetAttributes((Get-InventoryIoPath $Path))
    if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Reparse point is not allowed: $Path"
    }
    if (($attributes -band [IO.FileAttributes]::Directory) -eq 0) {
        throw "Expected a directory: $Path"
    }
}

function Assert-InventoryAncestors([string]$Path) {
    $ancestors = [Collections.Generic.List[string]]::new()
    $candidate = $Path
    while ($null -ne $candidate) {
        $ancestors.Add($candidate)
        $candidate = [IO.Path]::GetDirectoryName($candidate)
    }
    # Validate from the filesystem root down, before accessing a child through
    # a potentially redirected ancestor.
    for ($i = $ancestors.Count - 1; $i -ge 0; $i--) {
        Assert-InventoryDirectory $ancestors[$i]
    }
}

function Write-NewInventoryJson([string]$Path, [object]$Value) {
    $stream = [IO.FileStream]::new($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $writer = [IO.StreamWriter]::new($stream, $utf8)
        try { $writer.Write(($Value | ConvertTo-Json -Depth 12) + "`n") }
        finally { $writer.Dispose() }
    }
    finally { $stream.Dispose() }
}

function Read-InventoryDirectory([string]$Directory, [string]$Relative, [int]$Depth, [object]$Build) {
    if ($Depth -gt $MaxDepth) { throw "MaxDepth ($MaxDepth) exceeded at: $Directory" }
    Assert-InventoryDirectory $Directory
    $state.directoryCount++
    if ($state.directoryCount -gt $MaxDirectories) {
        throw "MaxDirectories ($MaxDirectories) exceeded at: $Directory"
    }
    if ($null -ne $Build) { $Build.directoryCount++ }

    # Appending '/' to directory sort keys gives full relative-path ordering:
    # 'a.txt' sorts before 'a/file', even though 'a' alone sorts before 'a.txt'.
    $entries = [Collections.Generic.SortedDictionary[string, IO.FileSystemInfo]]::new([StringComparer]::Ordinal)
    $options = [IO.EnumerationOptions]::new()
    $options.IgnoreInaccessible = $false
    $options.AttributesToSkip = 0
    $options.RecurseSubdirectories = $false
    foreach ($entry in [IO.DirectoryInfo]::new((Get-InventoryIoPath $Directory)).EnumerateFileSystemInfos('*', $options)) {
        $isDirectory = ($entry.Attributes -band [IO.FileAttributes]::Directory) -ne 0
        if ($Depth -eq 0 -and $isDirectory -and $entry.Name -match '(?i)(?<![\p{L}\p{N}_])GBA(?![\p{L}\p{N}_])') {
            # Deliberately exclude before inspecting a build target or its contents.
            if ($state.excludedBuildNames.Count -ge $MaxDirectories) {
                throw "MaxDirectories ($MaxDirectories) exceeded by the excluded build-name list at: $Directory"
            }
            $state.excludedBuildNames.Add($entry.Name)
            continue
        }
        # Bound discovery as well as traversal: sorting a huge directory must
        # not allocate unbounded metadata before the first row is emitted.
        if ($isDirectory) {
            $state.discoveredDirectoryCount++
            if ($state.discoveredDirectoryCount -gt $MaxDirectories) {
                throw "MaxDirectories ($MaxDirectories) exceeded while enumerating: $Directory"
            }
        }
        else {
            $state.discoveredFileCount++
            if ($state.discoveredFileCount -gt $MaxFiles) {
                throw "MaxFiles ($MaxFiles) exceeded while enumerating: $Directory"
            }
        }
        $key = $entry.Name + $(if ($isDirectory) { '/' } else { '' })
        $entries.Add($key, $entry)
    }

    foreach ($entry in $entries.Values) {
        # FileSystemInfo retains its internal extended path for Refresh and
        # metadata properties. Keep display/recursive paths prefix-free.
        $entryPath = [IO.Path]::Combine($Directory, $entry.Name)
        $relativePath = if ($Relative.Length -eq 0) { $entry.Name } else { $Relative + '/' + $entry.Name }
        # Refresh and explicitly check attributes so disappearance/access errors
        # cannot be converted into a silently omitted row.
        $entry.Refresh()
        $attributes = [IO.File]::GetAttributes((Get-InventoryIoPath $entryPath))
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse point is not allowed: $entryPath"
        }
        if (($attributes -band [IO.FileAttributes]::Directory) -ne 0) {
            if ($entry -isnot [IO.DirectoryInfo]) { throw "Source entry changed type during enumeration: $entryPath" }
            $childBuild = $Build
            if ($Depth -eq 0) {
                $childBuild = [ordered]@{ name = $entry.Name; fileCount = [long]0; totalBytes = [long]0; directoryCount = [long]0 }
                $state.builds.Add($childBuild)
            }
            Read-InventoryDirectory $entryPath $relativePath ($Depth + 1) $childBuild
            continue
        }
        if ($entry -isnot [IO.FileInfo]) { throw "Source entry changed type during enumeration: $entryPath" }
        $length = $entry.Length
        $mtime = $entry.LastWriteTimeUtc.ToString('O', $invariant)
        $state.fileCount++
        if ($state.fileCount -gt $MaxFiles) { throw "MaxFiles ($MaxFiles) exceeded at: $entryPath" }
        $state.totalBytes += $length
        if ($null -eq $Build) {
            $state.rootFileCount++
            $state.rootFileBytes += $length
        }
        else {
            $Build.fileCount++
            $Build.totalBytes += $length
        }
        # JSON string serialization preserves quotes, control characters, and
        # Unicode without confusing a path with a delimiter or a second row.
        $line = '{"path":' + [Text.Json.JsonSerializer]::Serialize($relativePath, [string], [Text.Json.JsonSerializerOptions]$null) +
            ',"length":' + $length.ToString($invariant) +
            ',"lastWriteTimeUtc":' + [Text.Json.JsonSerializer]::Serialize($mtime, [string], [Text.Json.JsonSerializerOptions]$null) + '}'
        $manifestWriter.WriteLine($line)
    }
}

$sourcePath = Get-FullInventoryPath $Source
$testOutputRoot = Get-FullInventoryPath (Join-Path $PSScriptRoot '../../../TestOutput')
Assert-InventoryAncestors $sourcePath
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $leaf = 'corpus_inventory_' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffffffZ', $invariant) + '_' + [Guid]::NewGuid().ToString('N')
    $OutputDirectory = Join-Path $testOutputRoot $leaf
}
$outputPath = Get-FullInventoryPath $OutputDirectory
if (-not (Test-InventoryDescendant $outputPath $testOutputRoot)) {
    throw "Output must be a fresh leaf below the repository TestOutput directory: $testOutputRoot"
}
if ($outputPath.Equals($sourcePath, $pathComparison) -or (Test-InventoryDescendant $outputPath $sourcePath)) {
    throw "Output must not be inside Source: $outputPath"
}
$outputParent = [IO.Path]::GetDirectoryName($outputPath)
# Only create TestOutput itself when absent; explicit nested parents must exist.
if ($outputParent.Equals($testOutputRoot, $pathComparison)) {
    Assert-InventoryAncestors ([IO.Path]::GetDirectoryName($testOutputRoot))
    if (-not [IO.Directory]::Exists($testOutputRoot)) {
        New-Item -ItemType Directory -Path $testOutputRoot -ErrorAction Stop | Out-Null
    }
}
Assert-InventoryAncestors $outputParent
# New-Item without -Force rejects an existing file, directory, or reparse leaf.
New-Item -ItemType Directory -Path $outputPath -ErrorAction Stop | Out-Null
Assert-InventoryAncestors $outputPath

$state = [ordered]@{
    fileCount = [long]0; totalBytes = [long]0; directoryCount = [long]0
    discoveredFileCount = [long]0; discoveredDirectoryCount = [long]1
    rootFileCount = [long]0; rootFileBytes = [long]0
    builds = [Collections.Generic.List[object]]::new()
    excludedBuildNames = [Collections.Generic.List[string]]::new()
}
$manifestPath = Join-Path $outputPath 'manifest.jsonl'
$manifestWriter = $null
try {
    $stream = [IO.FileStream]::new($manifestPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $manifestWriter = [IO.StreamWriter]::new($stream, $utf8)
    $manifestWriter.NewLine = "`n"
    Read-InventoryDirectory $sourcePath '' 0 $null
    $manifestWriter.Dispose()
    $manifestWriter = $null
    $state.excludedBuildNames.Sort([StringComparer]::Ordinal)
    $hash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $summary = [ordered]@{
        schemaVersion = 1
        complete = $true
        source = $sourcePath
        outputDirectory = $outputPath
        startedUtc = $startedUtc
        completedUtc = [DateTime]::UtcNow.ToString('O', $invariant)
        filesystemAtomic = $false
        sourceContentsRead = $false
        manifest = [ordered]@{
            file = 'manifest.jsonl'; encoding = 'UTF-8 without BOM'; newline = 'LF'
            ordering = 'source-relative path, ordinal'; sha256 = $hash
            hashScope = 'Manifest bytes only; does not authenticate source contents.'
        }
        limits = [ordered]@{ maxFiles = $MaxFiles; maxDirectories = $MaxDirectories; maxDepth = $MaxDepth }
        fileCount = $state.fileCount
        totalBytes = $state.totalBytes
        directoryCount = $state.directoryCount
        rootFileCount = $state.rootFileCount
        rootFileBytes = $state.rootFileBytes
        buildCount = $state.builds.Count
        builds = $state.builds.ToArray()
        excludedBuildNames = $state.excludedBuildNames.ToArray()
        exclusionRule = 'Immediate child directories with a standalone GBA token; contents not enumerated.'
        limitations = @(
            'Files can change during this metadata scan; keep the source quiescent.'
            'File content, content readability, alternate data streams, and empty-directory paths are not recorded.'
            'Reparse checks are safeguards, not protection against concurrent hostile path replacement.'
        )
    }
    Write-NewInventoryJson (Join-Path $outputPath 'summary.json') $summary
    Write-Output ([pscustomobject]@{ OutputDirectory = $outputPath; FileCount = $state.fileCount; BuildCount = $state.builds.Count; ManifestSha256 = $hash })
}
catch {
    $originalError = $_
    if ($null -ne $manifestWriter) { $manifestWriter.Dispose(); $manifestWriter = $null }
    try {
        Write-NewInventoryJson (Join-Path $outputPath 'failure.json') ([ordered]@{
            schemaVersion = 1; complete = $false; source = $sourcePath
            startedUtc = $startedUtc; failedUtc = [DateTime]::UtcNow.ToString('O', $invariant)
            error = $originalError.Exception.Message
            partialManifest = 'manifest.jsonl'; outputDirectory = $outputPath
        })
    }
    catch { Write-Warning "Could not write failure.json in '$outputPath': $($_.Exception.Message)" }
    throw $originalError
}
