#requires -Version 7.0
<#
.SYNOPSIS
Exercises corpus_inventory.ps1 on tiny, retained synthetic TestOutput fixtures.
.EXAMPLE
pwsh -NoProfile -File tools/validation/support/corpus_inventory_selftest.ps1
#>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$inventory = Join-Path $PSScriptRoot 'corpus_inventory.ps1'
$testOutput = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../TestOutput'))
$fixtureRoot = Join-Path $testOutput ('corpus_inventory_selftest_' + [Guid]::NewGuid().ToString('N'))
$candidate = [IO.Path]::GetDirectoryName($fixtureRoot)
while ($null -ne $candidate) {
    if ([IO.Directory]::Exists($candidate)) {
        if (([IO.File]::GetAttributes($candidate) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Self-test ancestor is a reparse point: $candidate"
        }
    }
    $candidate = [IO.Path]::GetDirectoryName($candidate)
}
if (-not [IO.Directory]::Exists($testOutput)) { New-Item -ItemType Directory -Path $testOutput | Out-Null }
New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
$source = Join-Path $fixtureRoot 'Builds'
New-Item -ItemType Directory -Path $source | Out-Null
$fixedUtc = [DateTime]::Parse('2020-01-02T03:04:05.0000000Z', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
$checks = [Collections.Generic.List[string]]::new()
$expectedFailures = [Collections.Generic.List[object]]::new()

function Assert-InventoryTest([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "Self-test failed: $Message (fixtures retained in $fixtureRoot)" }
    $checks.Add($Message)
}

function Assert-InventoryFailure([scriptblock]$Action, [string]$Pattern, [string]$Message) {
    $errorText = $null
    try { & $Action | Out-Null }
    catch { $errorText = $_.Exception.Message }
    Assert-InventoryTest ($null -ne $errorText -and $errorText -match $Pattern) $Message
    $expectedFailures.Add([ordered]@{ check = $Message; error = $errorText })
}

function Add-FixtureFile([string]$Relative, [byte[]]$Bytes) {
    $file = Join-Path $source $Relative
    if ($IsWindows) {
        $file = $file.Replace('/', '\')
        $file = if ($file.StartsWith('\\', [StringComparison]::Ordinal)) { '\\?\UNC\' + $file.Substring(2) } else { '\\?\' + $file }
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
    [IO.File]::WriteAllBytes($file, $Bytes)
    [IO.File]::SetLastWriteTimeUtc($file, $fixedUtc)
}

# Deliberately unsorted creation order, unusual legal names, prefix ordering,
# root-level files, empty builds, mobile/GBC, and an excluded GBA payload.
Add-FixtureFile 'Zulu (J2ME - Variants)/nested/[bracket] café.bin' ([byte[]](1, 2, 3))
Add-FixtureFile 'Alpha (GBC - Variants)/a/inside.bin' ([byte[]](4, 5))
Add-FixtureFile 'Alpha (GBC - Variants)/a.txt' ([byte[]](6))
Add-FixtureFile "Alpha (GBC - Variants)/apostrophe'`$name.bin" ([byte[]]::new(0))
Add-FixtureFile 'Excluded (2000-1-1, GBA - Final)/never-included.bin' ([byte[]](7, 8, 9, 10))
Add-FixtureFile 'root.bin' ([byte[]](11, 12))
# Literal Windows names must remain distinct from their trimmed counterparts.
# Extended paths are used only for creating these tiny synthetic fixtures.
Add-FixtureFile 'Literal (GC - Final)/b2 /trailing.bin ' ([byte[]](21))
Add-FixtureFile 'Literal (GC - Final)/b2/trailing.bin' ([byte[]](22, 23))
Add-FixtureFile 'Literal (GC - Final)/dot./file.bin.' ([byte[]](24, 25, 26))
Add-FixtureFile 'Literal (GC - Final)/dot/file.bin' ([byte[]](27, 28, 29, 30))
if ($IsWindows) {
    [IO.File]::SetAttributes((Join-Path $source 'Alpha (GBC - Variants)/a.txt'), [IO.FileAttributes]::Hidden)
}
New-Item -ItemType Directory -Path (Join-Path $source 'Empty (PC - Final)') | Out-Null
if (-not $IsWindows) {
    Add-FixtureFile "Zulu (J2ME - Variants)/quote`"line`nslash\name.bin" ([byte[]](13))
}

$first = & $inventory -Source $source -OutputDirectory (Join-Path $fixtureRoot 'first')
$second = & $inventory -Source $source -OutputDirectory (Join-Path $fixtureRoot 'second')
$manifest = Join-Path $first.OutputDirectory 'manifest.jsonl'
$summary = Get-Content -LiteralPath (Join-Path $first.OutputDirectory 'summary.json') -Raw | ConvertFrom-Json
$rawRows = [IO.File]::ReadAllLines($manifest)
$rows = @($rawRows | ForEach-Object { $_ | ConvertFrom-Json })
$expected = [Collections.Generic.List[string]]::new()
$expected.Add('Alpha (GBC - Variants)/a.txt')
$expected.Add('Alpha (GBC - Variants)/a/inside.bin')
$expected.Add("Alpha (GBC - Variants)/apostrophe'`$name.bin")
$expected.Add('Literal (GC - Final)/b2 /trailing.bin ')
$expected.Add('Literal (GC - Final)/b2/trailing.bin')
$expected.Add('Literal (GC - Final)/dot./file.bin.')
$expected.Add('Literal (GC - Final)/dot/file.bin')
$expected.Add('Zulu (J2ME - Variants)/nested/[bracket] café.bin')
if (-not $IsWindows) { $expected.Add("Zulu (J2ME - Variants)/quote`"line`nslash\name.bin") }
$expected.Add('root.bin')
$expected.Sort([StringComparer]::Ordinal)
Assert-InventoryTest (($rows.path | ConvertTo-Json -Compress) -ceq ($expected.ToArray() | ConvertTo-Json -Compress)) 'Exact source-relative paths and ordinal ordering'
Assert-InventoryTest ($summary.fileCount -eq $expected.Count -and $summary.buildCount -eq 4) 'Exact file and build totals, including mobile, GBC, and empty builds'
Assert-InventoryTest ($summary.totalBytes -eq $(if ($IsWindows) { 18 } else { 19 }) -and $summary.rootFileCount -eq 1 -and $summary.rootFileBytes -eq 2) 'Byte totals and root-level files'
$gbc = @($summary.builds | Where-Object name -eq 'Alpha (GBC - Variants)')[0]
Assert-InventoryTest ($gbc.fileCount -eq 3 -and $gbc.totalBytes -eq 3 -and $gbc.directoryCount -eq 2) 'Per-build file, byte, and directory totals'
$literalBuild = @($summary.builds | Where-Object name -eq 'Literal (GC - Final)')[0]
Assert-InventoryTest ($literalBuild.fileCount -eq 4 -and $literalBuild.totalBytes -eq 10 -and $literalBuild.directoryCount -eq 5) 'Trailing-space and trailing-dot directories remain distinct from trimmed names'
$literalRows = @($rows | Where-Object { $_.path.StartsWith('Literal (GC - Final)/', [StringComparison]::Ordinal) })
Assert-InventoryTest ((($literalRows | ForEach-Object { $_.length }) -join ',') -ceq '1,2,3,4') 'Trailing-space and trailing-dot files preserve exact metadata'
Assert-InventoryTest (@($rows | Where-Object { $_.path.Contains('\\?\') -or $_.path.Contains('\\.\') }).Count -eq 0) 'Internal Windows path prefixes never enter manifest paths'
Assert-InventoryTest ($summary.excludedBuildNames.Count -eq 1 -and $summary.excludedBuildNames[0] -ceq 'Excluded (2000-1-1, GBA - Final)') 'GBA build excluded and named'
# ConvertFrom-Json in newer PowerShell versions automatically parses dates.
# Inspect the actual JSON strings to verify the serialization, on all PS 7.x.
$utcStrings = @($rawRows | ForEach-Object {
    $document = [Text.Json.JsonDocument]::Parse([string]$_)
    try { $document.RootElement.GetProperty('lastWriteTimeUtc').GetString() }
    finally { $document.Dispose() }
})
Assert-InventoryTest (@($utcStrings | Where-Object { $_ -cne '2020-01-02T03:04:05.0000000Z' }).Count -eq 0) 'UTC timestamps preserved'
Assert-InventoryTest ($first.ManifestSha256 -ceq $second.ManifestSha256) 'Identical unchanged metadata produces identical manifests'
$actualHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash.ToLowerInvariant()
Assert-InventoryTest ($summary.manifest.sha256 -ceq $actualHash) 'Summary SHA-256 matches manifest bytes'
$manifestBytes = [IO.File]::ReadAllBytes($manifest)
Assert-InventoryTest ($manifestBytes[0] -eq 123 -and -not ($manifestBytes -contains [byte]13)) 'UTF-8 without BOM and LF line endings'
Assert-InventoryTest (-not $summary.filesystemAtomic -and -not $summary.sourceContentsRead) 'Snapshot limitations are explicit'
$literalOutput = Join-Path $fixtureRoot "[literal]'`$output"
$literalResult = & $inventory -Source $source -OutputDirectory $literalOutput
Assert-InventoryTest ($literalResult.OutputDirectory -ceq $literalOutput -and $literalResult.ManifestSha256 -ceq $first.ManifestSha256) 'Output path is literal, including brackets, apostrophe, and dollar sign'

Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $first.OutputDirectory } 'already exists|existiert' 'Existing output rejected'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $source 'output') } 'inside Source' 'Output inside source rejected'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $source } 'inside Source' 'Output equal to source rejected'
Assert-InventoryFailure { & $inventory -Source ([IO.Path]::GetPathRoot($fixtureRoot)) -OutputDirectory (Join-Path $fixtureRoot 'root-source-output') } 'inside Source' 'Filesystem-root source cannot bypass descendant rejection'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $testOutput } 'fresh leaf below' 'Broad output root rejected'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $PSScriptRoot 'never-create-here') } 'fresh leaf below' 'Output outside TestOutput rejected'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $fixtureRoot 'missing-parent/output') } 'Could not find|cannot find|does not exist|not find' 'Missing explicit output parent rejected'
Assert-InventoryFailure { & $inventory -Source (Join-Path $fixtureRoot 'missing') -OutputDirectory (Join-Path $fixtureRoot 'missing-source-output') } 'Could not find|cannot find|does not exist|not find' 'Missing source rejected'
Assert-InventoryFailure { & $inventory -Source (Join-Path $source 'root.bin') -OutputDirectory (Join-Path $fixtureRoot 'file-source-output') } 'Expected a directory' 'File source rejected'
if ($IsWindows) {
    foreach ($prefix in @('\\?\', '\\.\', '\??\', '\\??\', '//?/', '//./')) {
        Assert-InventoryFailure { & $inventory -Source ($prefix + $source) -OutputDirectory (Join-Path $fixtureRoot 'device-source-output') } 'device/extended paths are not allowed' "External Source prefix rejected: $prefix"
        Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory ($prefix + (Join-Path $fixtureRoot 'device-output')) } 'device/extended paths are not allowed' "External OutputDirectory prefix rejected: $prefix"
    }
    Assert-InventoryFailure { & $inventory -Source ($source + ' ') -OutputDirectory (Join-Path $fixtureRoot 'space-root-output') } 'root path components must not end' 'Trailing-space input root rejected before Win32 aliasing'
    Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $source 'output.') } 'root path components must not end' 'Trailing-dot output root rejected before Win32 aliasing'
}
$bounded = Join-Path $fixtureRoot 'bounded'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $bounded -MaxFiles 1 } 'MaxFiles' 'File bound fails explicitly'
Assert-InventoryTest ((Test-Path -LiteralPath (Join-Path $bounded 'failure.json')) -and -not (Test-Path -LiteralPath (Join-Path $bounded 'summary.json'))) 'Failed scan retains a failure report without a success summary'
$tooDeep = Join-Path $fixtureRoot 'too-deep'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $tooDeep -MaxDepth 1 } 'MaxDepth' 'Depth bound fails explicitly'
$tooManyDirectories = Join-Path $fixtureRoot 'too-many-directories'
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory $tooManyDirectories -MaxDirectories 1 } 'MaxDirectories' 'Directory bound fails explicitly'

# Junctions need no symlink privilege on Windows. All link targets remain in
# this fresh synthetic fixture; the test never modifies ACLs or deletes links.
$linkType = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
$linkTarget = Join-Path $fixtureRoot 'link-target'
New-Item -ItemType Directory -Path $linkTarget | Out-Null
$outputLink = Join-Path $fixtureRoot 'linked-output-parent'
New-Item -ItemType $linkType -Path $outputLink -Target $linkTarget | Out-Null
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $outputLink 'rejected') } 'Reparse point' 'Output reparse ancestor rejected'
$sourceLink = Join-Path $fixtureRoot 'linked-source'
New-Item -ItemType $linkType -Path $sourceLink -Target $source | Out-Null
Assert-InventoryFailure { & $inventory -Source $sourceLink -OutputDirectory (Join-Path $fixtureRoot 'rejected-source-link') } 'Reparse point' 'Source reparse ancestor rejected'
$includedLink = Join-Path $source 'Included (PC - Final)'
New-Item -ItemType $linkType -Path $includedLink -Target $linkTarget | Out-Null
Assert-InventoryFailure { & $inventory -Source $source -OutputDirectory (Join-Path $fixtureRoot 'rejected-included-link') } 'Reparse point' 'Included build reparse point rejected'

# A separate source with a GBA link to a directory containing another link
# would fail immediately if the inventory tried to descend into that build.
$excludedSource = Join-Path $fixtureRoot 'ExcludedOnly'
New-Item -ItemType Directory -Path $excludedSource | Out-Null
$poisonTarget = Join-Path $fixtureRoot 'poison-target'
New-Item -ItemType Directory -Path $poisonTarget | Out-Null
New-Item -ItemType $linkType -Path (Join-Path $linkTarget 'must-not-traverse') -Target $poisonTarget | Out-Null
New-Item -ItemType $linkType -Path (Join-Path $excludedSource 'Excluded (GBA - Final)') -Target $linkTarget | Out-Null
$excluded = & $inventory -Source $excludedSource -OutputDirectory (Join-Path $fixtureRoot 'excluded-link')
$excludedSummary = Get-Content -LiteralPath (Join-Path $excluded.OutputDirectory 'summary.json') -Raw | ConvertFrom-Json
Assert-InventoryTest ($excludedSummary.fileCount -eq 0 -and $excludedSummary.buildCount -eq 0 -and $excludedSummary.excludedBuildNames.Count -eq 1) 'GBA exclusion precedes link traversal'

$result = [ordered]@{
    passed = $checks.Count; fixtureDirectory = $fixtureRoot; checks = $checks.ToArray()
    expectedFailures = $expectedFailures.ToArray(); manifestSha256 = $first.ManifestSha256
    powershellVersion = $PSVersionTable.PSVersion.ToString()
    completedUtc = [DateTime]::UtcNow.ToString('O', [Globalization.CultureInfo]::InvariantCulture)
}
$reportPath = Join-Path $fixtureRoot 'selftest.json'
$reportStream = [IO.FileStream]::new($reportPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    $reportWriter = [IO.StreamWriter]::new($reportStream, [Text.UTF8Encoding]::new($false))
    try { $reportWriter.Write(($result | ConvertTo-Json -Depth 8) + "`n") }
    finally { $reportWriter.Dispose() }
}
finally { $reportStream.Dispose() }
[pscustomobject]@{ Passed = $checks.Count; FixtureDirectory = $fixtureRoot; Report = $reportPath }
