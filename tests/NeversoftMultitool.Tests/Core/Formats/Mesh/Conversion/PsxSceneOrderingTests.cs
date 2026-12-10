// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A PS1 level's faces carry the inputs of their build's ordering table into the packet route (O17, P2): every
///     placed triangle has a record, the sky is the last submission at the far entry with layer 0 painted first and
///     each layer's faces from last to first, and a THPS park's split semi-transparent faces are admitted because the
///     route draws them in that order.
/// </summary>
public sealed class PsxSceneOrderingTests(TestPaths paths)
{
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The depth of a key rises with the key, stays a normal float and stays below the clear of one.</summary>
    [Fact]
    public void KeyDepths_RiseWithTheKey_AndStayNormalBelowOne()
    {
        var rankMask = (1u << PsxSceneOrdering.RankBits) - 1;
        var lastInTable = ((uint)PsxOrderingTable.LastEntry << PsxSceneOrdering.RankBits) | rankMask;
        var largest = PsxSceneOrdering.BackgroundEntry << PsxSceneOrdering.RankBits | rankMask;
        uint[] keys = [0, 1, 2, rankMask, rankMask + 1, lastInTable, lastInTable + 1, largest - 1, largest];
        for (var index = 0; index < keys.Length; index++)
        {
            var depth = PsxSceneOrdering.Depth(keys[index]);
            Assert.True(float.IsNormal(depth) && depth > 0 && depth < 1, depth.ToString("R"));
            if (index != 0)
            {
                Assert.True(PsxSceneOrdering.Depth(keys[index - 1]) < depth);
            }
        }
    }

    /// <summary>A face just past the table's reach takes the first far entry, and each doubling of depth 256 more.</summary>
    [Fact]
    public void FarEntries_FollowTheLogOfDepth()
    {
        const float first = PsxSceneOrdering.TableReach + 1;
        Assert.Equal((uint)PsxOrderingTable.EntryCount, PsxSceneOrdering.FarEntry(first));
        Assert.Equal((uint)PsxOrderingTable.EntryCount + 256, PsxSceneOrdering.FarEntry(2 * first));
        Assert.Equal(PsxSceneOrdering.BackgroundEntry - 1, PsxSceneOrdering.FarEntry(float.MaxValue));
    }

    /// <summary>
    ///     Named parks of both THPS finals, refused until now for their split faces, are admitted for the view and for
    ///     one picture, and a Spider-Man level orders too; every placed triangle has a record and the sky sits at the far
    ///     entry above every world rank.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="file">The level file.</param>
    [CorpusTheory]
    [InlineData(Thps1, "skdown.psx")]
    [InlineData(Thps1, "skware.psx")]
    [InlineData(Thps2, "skhvn.psx")]
    [InlineData(SpiderMan, "l1a1_g.psx")]
    public void Levels_OrderEveryPlacedTriangle_AndPaintTheSkyFirst(string build, string file)
    {
        var token = TestContext.Current.CancellationToken;
        var (path, level) = Parse(build, file, token);
        var subset = PsxNativeSceneSubset.Create(level, token);
        var revision = ((PsxNativeSource)level.NativeSource!).File.Version;
        var ordering = PsxSceneOrdering.TryCreate(subset.Document, out var refusal, token);
        Assert.True(ordering is not null, refusal);
        foreach (var stillFrame in new[] { false, true })
        {
            var admitted = revision == 3
                ? PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(subset.Document, path, out var scene, out var reason,
                    token, stillFrame)
                : PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(subset.Document, path, out scene, out reason,
                    token, stillFrame);
            Assert.True(admitted, reason);
            Assert.NotNull(scene);
            var shared = PsxGpuProgramWriter.AttachPackets(scene, subset.Document, revision, ordering);
            Assert.NotNull(shared);
            Assert.Empty(ScenePs1GpuValidation.Check(shared));
            var sharedTriangles = shared.Nodes.Where(static node => node.MeshIndex.HasValue)
                .Sum(node => shared.Meshes[node.MeshIndex!.Value].Primitives.Sum(
                    static primitive => primitive.Ps1Ordering?.TriangleCount ?? 0));
            Assert.Equal(ordering.TriangleCount, sharedTriangles);
        }

        var sky = new List<(int Node, uint[] Ranks)>();
        var worldRanks = new List<uint>();
        for (var node = 0; node < subset.Document.Nodes.Count; node++)
        {
            if (subset.Document.Nodes[node].MeshIndex is not { } mesh)
            {
                continue;
            }
            var primitives = subset.Document.Meshes[mesh].Primitives;
            var ranks = new List<uint>();
            var background = false;
            for (var primitive = 0; primitive < primitives.Count; primitive++)
            {
                if (primitives[primitive].TriangleCount == 0)
                {
                    continue;
                }
                var first = ordering!.FirstRecord(node, mesh, primitive);
                Assert.NotNull(first);
                for (var triangle = 0; triangle < primitives[primitive].TriangleCount; triangle++)
                {
                    var record = ordering.Records.AsSpan((first!.Value + triangle) * PsxSceneOrdering.RecordWords,
                        PsxSceneOrdering.RecordWords);
                    background = (record[11] & PsxSceneOrdering.BackgroundFlag) != 0;
                    ranks.Add(record[7]);
                    if (background)
                    {
                        // A background face sits behind every entry wherever the camera is.
                        Assert.Equal(PsxSceneOrdering.BackgroundEntry,
                            ordering.Key(record, new Vector3(1000, -50, 3), Vector3.UnitZ) >> PsxSceneOrdering.RankBits);
                    }
                }
            }
            if (background)
            {
                sky.Add((node, ranks.ToArray()));
            }
            else
            {
                worldRanks.AddRange(ranks);
            }
        }
        if (sky.Count == 0)
        {
            return;
        }
        Assert.True(sky.Min(static layer => layer.Ranks.Min()) > worldRanks.DefaultIfEmpty().Max());
        // Layer 0, emitted first, is painted first: its ranks are the highest.
        var layerFloors = sky.Select(static layer => layer.Ranks.Min()).ToArray();
        Assert.Equal(layerFloors.OrderDescending(), layerFloors);
    }

    private (string Path, ModelDocument Level) Parse(string build, string file, CancellationToken token)
    {
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path == null, file + " is not available");
        var source = new FileSystemAssetSource(path);
        var level = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = file,
            OutputStem = Path.GetFileNameWithoutExtension(file),
            SourceKind = ModelSourceKind.Psx,
            PsxEngineProfile = PsxEngineProfileResolver.Resolve(source, token),
            ThpsPsxLevel = Park(path, token),
            IncludeLevelObjects = true,
            CancellationToken = token
        });
        return (path, level);
    }

    /// <summary>The park the executable's catalog names for a loose level file, as the app's row takes it.</summary>
    private static ThpsPsxLevelCatalog.Entry? Park(string path, CancellationToken token)
    {
        var directory = new FileInfo(path).Directory!;
        var executable = ThpsPsxLevelInstall.FindExecutable(directory.FullName) ??
            (string.Equals(directory.Name, "CD", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent
                ? ThpsPsxLevelInstall.FindExecutable(parent.FullName) : null);
        if (executable is null ||
            !ThpsPsxLevelCatalog.TryMatch(ThpsPsxLevelInstall.ReadCatalog(executable, token), Path.GetFileName(path),
                out var park))
        {
            return null;
        }
        return string.Equals(Path.GetFullPath(path),
            ThpsPsxLevelInstall.FindLoose(Path.GetDirectoryName(executable)!, park), StringComparison.OrdinalIgnoreCase)
            ? park : null;
    }
}
