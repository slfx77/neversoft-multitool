#requires -Version 7.6
<#
.SYNOPSIS
Samples a named THPS3 PS2 skater's authored idle from an existing NMT build.
.DESCRIPTION
Writes JSON lines. Each primitive row identifies its original mesh, node and primitive. Corner
rows link to it by instance; triangle, corner and vertex refer to the authoring document.
drawTriangle and drawCorner identify that same occurrence in native draw order. Rest rows include
the indexed bind position and UV. World positions include the
outfit's skin and profile height. The model is Y-up. For Blender world coordinates use (x,-z,y).
The default samples one triangle per primitive. Use -AllTriangles with an explicit .jsonl or
.jsonl.gz output file for a full comparison. Output paths must be new.
.EXAMPLE
./sample_thps3_skater_pose.ps1 -Actor hawk -Seconds 0,0.4,0.8 -OutputPath hawk.jsonl.gz
#>
[CmdletBinding()]
param(
    [string] $Profile,
    [string] $Actor = 'hawk',
    [float[]] $Seconds = @(0, 0.4),
    [ValidateRange(1, 4096)] [int] $TrianglesPerPrimitive = 1,
    [switch] $AllTriangles,
    [string] $OutputPath,
    [string] $AssemblyPath
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
if (!$Profile) {
    $Profile = Join-Path $root "Sample/Builds/Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)/SKATE3/Scripts/skater_profile.qb"
}
if (!$AssemblyPath) {
    $AssemblyPath = Join-Path $root 'src/NeversoftMultitool/bin/fast/Release/net10.0/NeversoftMultitool.dll'
}
if ($AllTriangles -and !$OutputPath) { throw '-AllTriangles requires -OutputPath.' }
if (!$Seconds.Count) { throw 'Supply at least one timestamp in seconds.' }
foreach ($time in $Seconds) {
    if (![float]::IsFinite($time) -or $time -lt 0) { throw "Invalid clip timestamp $time." }
}

$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$bin = [IO.Path]::GetDirectoryName($assembly.Location)
$rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
$native = Join-Path $bin "runtimes/$rid/native"
if (Test-Path -LiteralPath $native) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $bin 'Magick.NET-Q16-AnyCPU.dll'))
    [ImageMagick.MagickNET]::SetNativeLibraryDirectory($native)
}
$token = [Threading.CancellationToken]::None
$profilePath = (Resolve-Path -LiteralPath $Profile).Path
$source = [NeversoftMultitool.Core.Formats.FileSystemAssetSource]::new($profilePath)
$request = [NeversoftMultitool.Core.Formats.Mesh.Conversion.MeshImportRequest]@{
    Source = $source; FileName = $source.EntryName; OutputStem = $Actor
    SourceKind = 'RenderWareDff'; Thps3SkaterId = $Actor; CancellationToken = $token
}
$document = [NeversoftMultitool.Core.Formats.Mesh.Conversion.MeshModelParser]::new().Parse($request)
$adapter = $assembly.GetType('NeversoftMultitool.Core.Formats.Mesh.Conversion.DffPs2SkinSceneAdapter', $true)
$method = $adapter.GetMethod('TryAdapt', [Reflection.BindingFlags]'Static,NonPublic')
$arguments = [object[]]@($document, $profilePath, $null, $null, $token)
if (!$method.Invoke($null, $arguments)) { throw $arguments[3] }
$scene = $arguments[2]
if ($scene.Animations.Count -ne 1) { throw "Expected the selected gameplay idle, found $($scene.Animations.Count) clips." }
$evaluator = [Slfx77.Multitool.Core.Models.ScenePoseEvaluator]::CreateRetainingSourceGeometry($scene, $false, $token)
$pose = $evaluator.CreateWorkspace(0, $token)

# Native draws are reordered to the original BinMesh and split into consecutive inverse-bind
# groups. Reuse its authoritative source-to-draw map; primitive names repeat within this outfit.
$mappingMethod = $assembly.GetType('NeversoftMultitool.Core.Formats.Mesh.Conversion.DffBinMeshPrimitiveOrder', $true).
    GetMethod('TryCreate', [Reflection.BindingFlags]'Static,NonPublic')
$mappingArgs = [object[]]@($document, $true, $null, $null, $token, $true, $true)
if (!$mappingMethod.Invoke($null, $mappingArgs)) { throw $mappingArgs[3] }
$drawOrder = $mappingArgs[2][0]
$sourceMesh = $document.Meshes[0]
$starts = @(0)
foreach ($mesh in $scene.Meshes) { $starts += $starts[-1] + $mesh.Primitives.Count }
if ($starts[-1] -ne $drawOrder.Length) { throw 'The source draw count differs from the native scene.' }

function Write-Row($row) { $writer.WriteLine((ConvertTo-Json -InputObject $row -Depth 4 -Compress)) }
function Xyz($v) { ,@($v.X, $v.Y, $v.Z) }

$writer = [Console]::Out
$created = $false
$complete = $false
try {
    if ($OutputPath) {
        $outputFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
        $stream = [IO.File]::Open($outputFile, [IO.FileMode]::CreateNew)
        $created = $true
        if ($outputFile.EndsWith('.gz', [StringComparison]::OrdinalIgnoreCase)) {
            $stream = [IO.Compression.GzipStream]::new($stream, [IO.Compression.CompressionLevel]::Fastest)
        }
        $writer = [IO.StreamWriter]::new($stream, [Text.UTF8Encoding]::new($false))
    }
    Write-Row ([ordered]@{ kind='actor'; actor=$Actor; clip=$scene.Animations[0].Name; times=$Seconds; basis='Y-up model world' })
    foreach ($time in @($null) + $Seconds) {
        $rest = $null -eq $time
        if ($rest) { $evaluator.EvaluateRest($pose, $token) }
        else { $evaluator.EvaluateClip($pose, 0, [float]$time, $token) }
        for ($i=0; $i -lt $pose.Instances.Count; $i++) {
            $instance = $pose.Instances[$i]
            $primitive = $scene.Meshes[$instance.MeshIndex].Primitives[$instance.PrimitiveIndex]
            $order = $drawOrder[$starts[$instance.MeshIndex] + $instance.PrimitiveIndex]
            $author = $sourceMesh.Primitives[$order.Item1]
            if ($primitive.Name -cne $author.Name -or $primitive.Vertices.Count -ne $author.Vertices.Length) {
                throw "Source draw identity mismatch for instance $i."
            }
            $world = $pose.GetWorldPositions($i).ToArray()
            $triangles = [int]($primitive.Indices.Count / 3)
            $count = if ($AllTriangles) { $triangles } else { [Math]::Min($TrianglesPerPrimitive, $triangles) }
            if ($rest) {
                Write-Row ([ordered]@{ kind='primitive'; instance=$i; sourceNode=0; meshName=$sourceMesh.Name
                    primitive=$order.Item1; name=$author.Name; material=$document.Materials[$author.MaterialIndex].Name
                    materialIndex=$author.MaterialIndex; vertexCount=$author.Vertices.Length; drawNode=$instance.NodeIndex
                    drawMesh=$instance.MeshIndex; drawPrimitive=$instance.PrimitiveIndex; skin=$instance.SkinIndex; triangles=$triangles })
            }
            for ($sample=0; $sample -lt $count; $sample++) {
                $face = [int][Math]::Floor(($sample + 0.5) * $triangles / $count)
                for ($corner=0; $corner -lt 3; $corner++) {
                    $index = $primitive.Indices[3 * $face + $corner]
                    # DFF authoring vertices are expanded, one per original surviving corner.
                    if ($index -ne $order.Item2[3 * $face + $corner] -or $author.Indices[$index] -ne $index) {
                        throw "Source corner mismatch for instance $i, face $face, corner $corner."
                    }
                    $row = [ordered]@{ kind='pose'; instance=$i; triangle=[int][Math]::Floor($index / 3); corner=$index % 3
                        vertex=$index; drawTriangle=$face; drawCorner=$corner
                        seconds=$time; world=(Xyz $world[$index]) }
                    if ($rest) {
                        $vertex = $author.Vertices[$index]
                        if ($vertex.Position -ne $primitive.Vertices[$index].Position -or
                            $vertex.TexCoord -ne $primitive.Vertices[$index].TexCoord) { throw "Source vertex mismatch: $index" }
                        $row.kind = 'rest'
                        $row.bind = Xyz $vertex.Position
                        $row.uv = @($vertex.TexCoord.X, $vertex.TexCoord.Y)
                    }
                    Write-Row $row
                }
            }
        }
    }
    $writer.Flush()
    $complete = $true
} finally {
    if ($created) {
        if ($writer -ne [Console]::Out) { $writer.Dispose() } else { $stream.Dispose() }
        if (!$complete) { [IO.File]::Delete($outputFile) }
    }
}
