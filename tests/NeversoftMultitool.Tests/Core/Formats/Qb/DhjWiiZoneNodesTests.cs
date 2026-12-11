// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiZoneNodesTests(TestPaths paths)
{
    [Fact]
    public void LiteralProjectionPreservesUnknownRowsAndLocalOverrides()
    {
        var script = Script(
            Node(Assign("Name", N(1)), Assign("Class", N(2)), [N("CreatedAtStart")]),
            Node(Assign("Name", N(3)), [N("local_template")], Assign("Scale", V(2, 3, 4))),
            Node(Assign("Name", N(4)), [N("external_template")]),
            [I(9)],
            Node(Assign("Class", N(5)), Assign("Class", N(6)), Assign("Pos", V(float.NaN, 0, 0))));
        script.Tokens.AddRange(Global("local_template", Node(Assign("Class", N(7)),
            [N("CreatedAtStart")], Assign("Size", I(2)), Assign("Scale", I(8)))));

        var nodes = Read(script);
        Assert.Equal(5, nodes.Count);
        Assert.Equal(2u, nodes[0].Class);
        Assert.False(nodes[0].ClassInherited);
        Assert.True(nodes[0].CreatedAtStart);
        Assert.Equal(7u, nodes[1].Class);
        Assert.True(nodes[1].ClassInherited);
        Assert.Equal(Key.HashLower("local_template"), nodes[1].Template);
        Assert.Equal(3u, nodes[1].Name);
        Assert.True(nodes[1].CreatedAtStart);
        Assert.Equal(2f, nodes[1].Size?.Scalar);
        Assert.Equal(new Vector3(2, 3, 4), nodes[1].Scale?.Vector);
        Assert.Null(nodes[1].Scale?.Scalar);
        Assert.Equal(4u, nodes[2].Name);
        Assert.Null(nodes[2].Class);
        Assert.Null(nodes[2].CreatedAtStart);
        Assert.Equal(3, nodes[3].Index);
        Assert.Null(nodes[3].Name);
        Assert.Null(nodes[4].Class);
        Assert.Null(nodes[4].Pos);
    }

    [Fact]
    public void ModelRetainsTypedIdentityAndLocalTemplateInheritance()
    {
        var script = Script(
            Node(Assign("Model", N(0x178B))),
            Node([N("vehicle")]),
            Node([N("vehicle")], Assign("Model", N(0x178B))),
            Node([N("vehicle")], Assign("Model", I(0x1458))),
            Node(Assign("Model", new QbToken { Type = QbTokenType.HexInteger, HexValue = 0x1458 })),
            Node(Assign("Model", N(1)), Assign("Model", N(2))));
        script.Tokens.AddRange(Global("vehicle", Node(Assign("Model", N(0x1458)))));

        var nodes = Read(script);
        Assert.Equal(0x178Bu, nodes[0].ModelStringIndex);
        Assert.Equal(0x1458u, nodes[1].ModelStringIndex);
        Assert.Equal(0x178Bu, nodes[2].ModelStringIndex);
        Assert.Null(nodes[3].ModelStringIndex);
        Assert.Null(nodes[4].ModelStringIndex);
        Assert.Null(nodes[5].ModelStringIndex);
        Assert.All(nodes, node => Assert.Null(node.CreatedAtStart));
    }

    [Fact]
    public void MultipleCyclicOrAmbiguousTemplatesDoNotChooseAnInheritedClass()
    {
        var script = Script(
            Node(Assign("Name", N(1)), [N("first"), N("second")]),
            Node(Assign("Name", N(2)), [N("cycle")]),
            Node(Assign("Name", N(3)), [N("ambiguous")]),
            Node(Assign("Class", N(9)), [N("cycle")], Assign("CreatedAtStart", I(0))));
        script.Tokens.AddRange(Global("first", Node(Assign("Class", N(4)))));
        script.Tokens.AddRange(Global("second", Node(Assign("Class", N(5)))));
        script.Tokens.AddRange(Global("cycle", Node([N("cycle")], Assign("Class", N(6)))));
        script.Tokens.AddRange(Global("ambiguous", Node(Assign("Class", N(7)))));
        script.Tokens.AddRange(Global("ambiguous", Node(Assign("Class", N(8)))));

        var nodes = Read(script);
        Assert.All(nodes.Take(3), node => Assert.Null(node.Class));
        Assert.All(nodes, node => Assert.False(node.ClassInherited));
        Assert.Equal(9u, nodes[3].Class);
        Assert.False(nodes[3].CreatedAtStart);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void NodeOwnerAndUniqueTypedOccurrenceAreRequiredBeforeReading(int variant)
    {
        var main = Entry(".geom", "worlds\\worldzones\\z_hk09\\z_hk09.scn", 0);
        var node = Entry(variant == 3 ? ".qb" : ".nqb", "worlds\\worldzones\\z_hk09\\z_hk09.qb",
            variant == 0 ? 123 : main.PakAssetChecksum);
        node.InCompanion = variant == 1;
        List<ArchiveEntry> entries = [main, node];
        if (variant == 2)
        {
            entries.Add(node);
        }
        using var input = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => DhjWiiZoneNodes.Read(input, entries, "Z_HK09"));
        Assert.True(input.CanRead);
    }

    [Fact]
    public void CancellationPrecedesSourceAccess()
    {
        using var input = new MemoryStream();
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var error = Assert.Throws<OperationCanceledException>(() =>
            DhjWiiZoneNodes.Read(input, [], "Z_HK09", canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.True(input.CanRead);
    }

    [CorpusFact]
    public void HongKong06RetainsSevenTemplateTaxisAndTheDirectCivicModel()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(root, "worlds", "worldzones", "z_hk06", "z_hk06.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii HK06 package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var nodes = DhjWiiZoneNodes.Read(DhjWiiZoneSection.Open(root, "Z_HK06", token), token);
        var models = nodes.Where(node => node.ModelStringIndex.HasValue).ToArray();
        Assert.Equal(640, nodes.Count);
        Assert.Equal(8, models.Length);
        var taxis = models.Where(node => node.ModelStringIndex == 0x1458).ToArray();
        Assert.Equal([451, 452, 454, 455, 456, 457, 458], taxis.Select(node => node.Index));
        Assert.All(taxis, node => Assert.Equal(0x7AE2742Du, node.Template));
        var civic = Assert.Single(models, node => node.ModelStringIndex == 0x178B);
        Assert.Equal(453, civic.Index);
        Assert.Equal(0xA46F60C5u, civic.Name);
        Assert.Null(civic.Template);
        Assert.All(models, node =>
        {
            Assert.Equal(0xE47F1B79u, node.Class);
            Assert.True(node.CreatedAtStart);
        });
    }

    [CorpusFact]
    public void HeadzoneLiteralsRemainReadableWithoutInterpretingTheirCompiledFunctions()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var token = TestContext.Current.CancellationToken;
        foreach (var (zone, count) in new[] { ("z_mpsr1", 788), ("z_edn", 2126), ("z_alp", 1774) })
        {
            var package = Path.Combine(root, "worlds", "worldzones", zone, zone + ".pak.ngc");
            Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii headzone is unavailable.");
            var nodes = DhjWiiZoneNodes.Read(DhjWiiZoneSection.Open(root, zone, token), token);
            Assert.Equal(count, nodes.Count);
            Assert.Contains(nodes, node => node.Name.HasValue && node.Pos.HasValue);
        }
    }

    [CorpusFact]
    public void HongKong09RetainsExplicitAndLocallyInheritedOriginalObjectNodes()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(root, "worlds", "worldzones", "z_hk09", "z_hk09.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii HK09 package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var section = DhjWiiZoneSection.Open(root, "Z_HK09", token);
        var nodes = DhjWiiZoneNodes.Read(section, token);
        Assert.Equal(518, nodes.Count);
        var explicitNode = Assert.Single(nodes, node => node.Name == 0xFC863683);
        Assert.Equal(51, explicitNode.Index);
        Assert.Equal(0xB7B3BD86u, explicitNode.Class);
        Assert.False(explicitNode.ClassInherited);
        Assert.True(explicitNode.CreatedAtStart);
        Assert.Equal(new Vector3(-24001.7734375f, -15079.408203125f, 46664.06640625f), explicitNode.Pos);

        var first = Assert.Single(nodes, node => node.Name == 0xC1251327);
        var second = Assert.Single(nodes, node => node.Name == 0xB62223B1);
        Assert.Equal(178, first.Index);
        Assert.Equal(179, second.Index);
        foreach (var node in new[] { first, second })
        {
            Assert.Equal(0xB7B3BD86u, node.Class);
            Assert.True(node.ClassInherited);
            Assert.Equal(0xFD43CC06u, node.Template);
            Assert.True(node.CreatedAtStart);
            Assert.Null(node.Size);
            Assert.Null(node.Scale);
        }
        Assert.Equal(new Vector3(-26655.560546875f, -15177.8046875f, 47309.61328125f), first.Pos);
        Assert.Equal(new Vector3(0, -2.8361599445343018f, 0), first.Angles);
        Assert.Equal(new Vector3(-26496.154296875f, -15177.513671875f, 47377.28515625f), second.Pos);

        using var input = File.OpenRead(package);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
        Assert.Equal(nodes, DhjWiiZoneNodes.Read(input, entries, "Z_HK09", token));
        Assert.True(input.CanRead);
    }

    private static ArchiveEntry Entry(string type, string path, uint parent) => new()
    {
        PakTypeHash = Key.HashLower(type), PakAssetChecksum = Key.HashLower(path), PakParentChecksum = parent,
        Offset = 32, Size = 32
    };

    private static IReadOnlyList<DhjWiiZoneNode> Read(QbFile file) =>
        DhjWiiZoneNodes.Read(new Thps3ProQb(file, TestContext.Current.CancellationToken), "Z_HK09",
            TestContext.Current.CancellationToken);

    private static QbFile Script(params QbToken[][] nodes) => new()
    {
        FileName = "Z_HK09.qb",
        Tokens = [N("Z_HK09_NodeArray"), T(QbTokenType.Equals), T(QbTokenType.StartArray),
            .. nodes.SelectMany(static node => node), T(QbTokenType.EndArray)]
    };

    private static QbToken[] Global(string name, QbToken[] value) => [N(name), T(QbTokenType.Equals), .. value];
    private static QbToken[] Node(params QbToken[][] fields) =>
        [T(QbTokenType.StartStruct), .. fields.SelectMany(static field => field), T(QbTokenType.EndStruct)];
    private static QbToken[] Assign(string name, QbToken value) => [N(name), T(QbTokenType.Equals), value];
    private static QbToken T(QbTokenType kind) => new() { Type = kind };
    private static QbToken N(string name) => N(Key.HashLower(name));
    private static QbToken N(uint key) => new() { Type = QbTokenType.Name, NameChecksum = key };
    private static QbToken I(int value) => new() { Type = QbTokenType.Integer, IntValue = value };
    private static QbToken V(float x, float y, float z) =>
        new() { Type = QbTokenType.Vector, FloatX = x, FloatY = y, FloatZ = z };
}
