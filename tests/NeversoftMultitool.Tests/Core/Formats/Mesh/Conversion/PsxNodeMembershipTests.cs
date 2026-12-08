// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Every PS1 writer call records the node ranges it emits, and a rolled-back layer drops its ranges.</summary>
public sealed class PsxNodeMembershipTests(TestPaths paths)
{
    private const string SpiderManFinalBuild = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps1FinalBuild = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    [Fact]
    public void Ranges_AreOrderedFoundAndTruncated()
    {
        var file = EmptyFile();
        var membership = new PsxNodeMembership();
        membership.Add(Range(file, 0, 2));
        membership.Add(Range(file, 2, 2));
        membership.Add(Range(file, 3, 6));

        Assert.Equal(2, membership.Count);
        Assert.Equal(0, membership.Find(1)!.FirstNode);
        Assert.Null(membership.Find(2));
        Assert.Equal(3, membership.Find(5)!.FirstNode);
        Assert.Null(membership.Find(6));
        Assert.Throws<ArgumentException>(() => membership.Add(Range(file, 5, 7)));

        membership.Truncate(1);
        Assert.Single(membership.Ranges);
        Assert.Null(membership.Find(4));
    }

    [Fact]
    public void WriterContextRollback_DropsTheRangesOfTheRolledBackLayer()
    {
        var file = EmptyFile();
        var context = new PsxGeometryWriter.PsxGeometryWriterContext();
        context.Membership.Add(Range(file, 0, 1));
        var point = context.CaptureRollbackPoint();
        context.Membership.Add(Range(file, 1, 4));

        context.Restore(point);

        Assert.Single(context.Membership.Ranges);
    }

    [CorpusFact]
    public void SpiderManLevel_RecordsGeometryBankItemsAndSkyRanges()
    {
        var document = ParseLevel(SpiderManFinalBuild, "l1a1_g.psx", null);
        var membership = ((PsxNativeSource)document.NativeSource!).NodeMembership;

        AssertCoversEveryMeshNode(document, membership);
        Assert.Contains(membership.Ranges, static range => range is { Pass: PsxNodePass.Geometry, TriggerNodeIndex: null });
        Assert.Contains(membership.Ranges, static range => range.Pass == PsxNodePass.ObjectBank);
        Assert.Contains(membership.Ranges, static range => range is { Pass: PsxNodePass.Items, TriggerNodeIndex: not null });
        Assert.Contains(membership.Ranges, static range => range.Kind == PsxNodeRangeKind.Sky);
        Assert.All(membership.Ranges.Where(static range => range.Pass != PsxNodePass.Traffic), static range =>
            Assert.Equal(range.File.Objects[range.ObjectIndex!.Value].MeshIndex, range.MeshIndex));
    }

    [CorpusFact]
    public void ScriptedTraffic_RecordsOneTrafficRangePerPlacement()
    {
        var hash = QbKey.Hash("SKDOWN");
        var document = ParseLevel(Thps1FinalBuild, "skdown.psx",
            new Dictionary<string, bool> { [$"psx.scripted_traffic.{hash:X8}"] = true });
        var membership = ((PsxNativeSource)document.NativeSource!).NodeMembership;

        AssertCoversEveryMeshNode(document, membership);
        var traffic = membership.Ranges.Where(static range => range.Pass == PsxNodePass.Traffic).ToArray();
        Assert.Equal(3, traffic.Length);
        Assert.All(traffic, range =>
        {
            Assert.Equal(PsxNodeRangeKind.Traffic, range.Kind);
            Assert.Null(range.MeshIndex);
            Assert.NotNull(range.TriggerNodeIndex);
            Assert.All(Enumerable.Range(range.FirstNode, range.EndNode - range.FirstNode), node =>
                Assert.StartsWith("traffic_", document.Nodes[node].Name, StringComparison.Ordinal));
        });
    }

    private ModelDocument ParseLevel(string build, string fileName, IReadOnlyDictionary<string, bool>? overrides)
    {
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path == null, $"{build} {fileName} is not available");
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = fileName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = true,
            VisibilityOverrides = overrides
        });
    }

    private static void AssertCoversEveryMeshNode(ModelDocument document, PsxNodeMembership membership)
    {
        Assert.NotEmpty(membership.Ranges);
        for (var index = 1; index < membership.Count; index++)
        {
            Assert.True(membership.Ranges[index].FirstNode >= membership.Ranges[index - 1].EndNode);
        }
        Assert.True(membership.Ranges[^1].EndNode <= document.Nodes.Count);
        for (var node = 0; node < document.Nodes.Count; node++)
        {
            if (document.Nodes[node].MeshIndex is not null)
            {
                Assert.NotNull(membership.Find(node));
            }
        }
    }

    private static PsxNodeRange Range(PsxMeshFile file, int first, int end) =>
        new(PsxNodePass.Geometry, PsxNodeRangeKind.Object, file, null, 0, 0, null, first, end);

    private static PsxMeshFile EmptyFile() => new()
    {
        Version = 4, FormatRevision = PsxMeshFormatRevision.NeversoftV4,
        Objects = [], Meshes = [], MeshNameHashes = [], TextureHashes = []
    };
}
