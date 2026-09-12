<#
.SYNOPSIS
    Expands a Windows Installer package (the .msi plus its .cab cabinets) into the tree the
    installer would have written, for CorpusTool's `nsMsiExpand` extractor.

.DESCRIPTION
    Ported 2026-09-09 from SampleGeneratorBuildOperations.ExpandMsiInstaller / ReadMsiFileTable
    (tools/corpus/SampleGenerator) so the corpus generator can live outside this repository.

    The largest .msi under InputDir is the package. Its File table maps each opaque cabinet
    member key to a component, each component to a directory, and the Directory table chains
    those up to the install root; that is the only source of real file names, because the
    cabinets themselves carry the keys. Every .cab under InputDir is flattened with `7z e`
    (the archive-supplied paths are keys too, never honoured), then each member is moved to
    the path the File table gives it. Loose files beside the package (top level of InputDir
    only, .cab/.msi/.mst excluded) are copied across unchanged, as the original did.

    The File table is read through the WindowsInstaller.Installer COM object. That call is
    made from Windows PowerShell 5.1, which the original was written against; when this
    script runs under PowerShell 7 it re-invokes itself there for that one step.

    OutputDir is left alone when it already holds files: the extractor is idempotent, and a
    second run must not throw a first run's result away.

.PARAMETER InputDir
    The directory holding the .msi and its .cab files (searched recursively).

.PARAMETER OutputDir
    Where the installed tree is written. Created; refused only when it is a file.

.PARAMETER ReadTable
    Internal. Print the File table of the given .msi as "key<TAB>relative/path" lines and exit.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$InputDir,

    [Parameter(Position = 1)]
    [string]$OutputDir,

    [string]$ReadTable
)

$ErrorActionPreference = 'Stop'

function Read-MsiFileTable {
    param([string]$MsiPath)

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.OpenDatabase($MsiPath, 0)

    $dirs = @{}
    $v = $db.OpenView('SELECT Directory, Directory_Parent, DefaultDir FROM Directory')
    $v.Execute()
    $r = $v.Fetch()
    while ($null -ne $r) {
        $k = $r.StringData(1); $p = $r.StringData(2); $d = $r.StringData(3)
        if ($d.Contains('|')) { $d = $d.Split('|')[1] }
        if ($d.Contains(':')) { $d = $d.Split(':')[0] }
        $dirs[$k] = @($p, $d)
        $r = $v.Fetch()
    }
    $v.Close()

    $comps = @{}
    $v2 = $db.OpenView('SELECT Component, Directory_ FROM Component')
    $v2.Execute()
    $r2 = $v2.Fetch()
    while ($null -ne $r2) {
        $comps[$r2.StringData(1)] = $r2.StringData(2)
        $r2 = $v2.Fetch()
    }
    $v2.Close()

    function Get-DirPath($key, $visited) {
        if (-not $key -or $visited.Contains($key) -or -not $dirs.ContainsKey($key)) { return '' }
        $visited.Add($key) | Out-Null
        $parent = $dirs[$key][0]; $name = $dirs[$key][1]
        if ($name -eq 'SourceDir' -or $name -eq '.') { $name = '' }
        $pp = Get-DirPath $parent $visited
        if ($pp -and $name) { return "$pp/$name" }
        return $(if ($pp) { $pp } else { $name })
    }

    $v3 = $db.OpenView('SELECT File, Component_, FileName FROM File')
    $v3.Execute()
    $r3 = $v3.Fetch()
    while ($null -ne $r3) {
        $guid = $r3.StringData(1)
        $comp = $r3.StringData(2)
        $fn = $r3.StringData(3)
        if ($fn.Contains('|')) { $fn = $fn.Split('|')[1] }
        $dirKey = $comps[$comp]
        $dirPath = Get-DirPath $dirKey (New-Object System.Collections.ArrayList)
        if ($dirPath) { Write-Output "$guid`t$dirPath/$fn" } else { Write-Output "$guid`t$fn" }
        $r3 = $v3.Fetch()
    }
    $v3.Close()
}

if ($ReadTable) {
    Read-MsiFileTable -MsiPath $ReadTable
    exit 0
}

if (-not $InputDir -or -not $OutputDir) {
    Write-Error 'usage: expand-msi.ps1 <InputDir> <OutputDir>'
    exit 2
}

$InputDir = (Resolve-Path -LiteralPath $InputDir).Path
if (Test-Path -LiteralPath $OutputDir -PathType Leaf) {
    Write-Error "OutputDir is a file: $OutputDir"
    exit 2
}

if ((Test-Path -LiteralPath $OutputDir) -and (Get-ChildItem -LiteralPath $OutputDir -Force | Select-Object -First 1)) {
    Write-Output "expand-msi: $OutputDir already holds files; nothing to do"
    exit 0
}

$msi = Get-ChildItem -LiteralPath $InputDir -Recurse -File -Filter '*.msi' |
    Sort-Object Length -Descending | Select-Object -First 1
if (-not $msi) {
    Write-Error "no .msi under $InputDir"
    exit 1
}

# The COM step runs in Windows PowerShell 5.1 when we are not already there.
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    $tableLines = Read-MsiFileTable -MsiPath $msi.FullName
} else {
    $tableLines = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -ReadTable $msi.FullName
    if ($LASTEXITCODE -ne 0) {
        Write-Error "reading the File table of $($msi.Name) failed (exit $LASTEXITCODE)"
        exit 1
    }
}

$fileMap = @{}
foreach ($line in @($tableLines)) {
    if (-not $line) { continue }
    $parts = ([string]$line).Trim().Split("`t", 2)
    if ($parts.Length -eq 2) { $fileMap[$parts[0]] = $parts[1] }
}

if ($fileMap.Count -eq 0) {
    Write-Error "the File table of $($msi.Name) is empty"
    exit 1
}

$sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
if (-not $sevenZip) {
    Write-Error '7z is not on PATH'
    exit 1
}

$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("CorpusTool_MsiExpand_" + [Guid]::NewGuid().ToString('N'))
$cabDir = Join-Path $temp 'cabs'
New-Item -ItemType Directory -Force -Path $cabDir | Out-Null

try {
    foreach ($cab in Get-ChildItem -LiteralPath $InputDir -Recurse -File -Filter '*.cab') {
        # Flatten: the members are File-table keys, so any directory a cabinet carries is noise.
        & $sevenZip.Source e $cab.FullName "-o$cabDir" -y | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Error "7z failed on $($cab.Name) (exit $LASTEXITCODE)"
            exit 1
        }
    }

    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    $outputRoot = (Resolve-Path -LiteralPath $OutputDir).Path.TrimEnd('\', '/')
    $installed = 0
    foreach ($member in Get-ChildItem -LiteralPath $cabDir -File) {
        $relative = $fileMap[$member.Name]
        if (-not $relative) { continue }

        $target = [System.IO.Path]::GetFullPath((Join-Path $outputRoot ($relative -replace '/', '\')))
        if (-not $target.StartsWith($outputRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Error "File table entry escapes the output directory: $relative"
            exit 1
        }

        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Move-Item -LiteralPath $member.FullName -Destination $target -Force
        $installed++
    }

    foreach ($loose in Get-ChildItem -LiteralPath $InputDir -File) {
        if ($loose.Extension -in '.cab', '.msi', '.mst') { continue }
        $target = Join-Path $outputRoot $loose.Name
        if (-not (Test-Path -LiteralPath $target)) {
            Copy-Item -LiteralPath $loose.FullName -Destination $target
            $installed++
        }
    }

    Write-Output "expand-msi: $installed file(s) from $($msi.Name) into $OutputDir"
    exit 0
}
finally {
    if (Test-Path -LiteralPath $temp) {
        Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
