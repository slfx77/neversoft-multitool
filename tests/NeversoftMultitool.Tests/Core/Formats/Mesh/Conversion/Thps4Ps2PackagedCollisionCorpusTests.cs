using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps4Ps2PackagedCollisionCorpusTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    // Independent strict PRE/LZSS + v8/BSP walk retained in TestOutput's
    // thps4-packaged-collision-triage-20260905/alignment-report.json before these tests.
    private static readonly Fixture[] Fixtures =
    [
        new("alc", 1813282, 777, 55005, 23700, 22208, 45862, 5776, 6553, 98949, 581, 2552, 141023,
            "ecda364a050e7fa4ae638aaa9682d1afa6e229dc71ecc6d02db6baae8d15ecb4",
            "651c6991856b2d02e11c16e8864f77765e846fd56eba25911eadc30975da11b7",
            "0c1eb1b96d8d1a765cc57b338df09e9803a6d2eb0ecd9ce27cfc81c04eb74b36"),
        new("cnv", 1370400, 860, 38412, 6644, 27940, 34494, 5581, 6441, 89684, 749, 2264, 117006,
            "beeeb17a3c053e7ddab37905e2bdc47efa97c2f9a744070dab5782e65953b84d",
            "1ac6fbaf66db0bf2ba84959c62509bb29760d6ecd1fa5ab3d90c4b2202e88aa6",
            "a3153ded02821cb766a1668539558022103bfacdab70cd68dfeedf4ac4263339"),
        new("hof", 2241184, 651, 64030, 33723, 26136, 59769, 7522, 8173, 138714, 549, 1745, 140696,
            "9deea3b15d680e40ad7bab2bc2212f02ca04ecf3b686fbfb49c15da8b5e84829",
            "c86240ac460f6a10fe1730fb6413b58973322575c4ec0c9bee3ef2d27d5b73c6",
            "d9bf8d55b3da184cf793946432eb414cb927c369ee9c8e42475d396f089ad616"),
        new("jnk", 1771712, 1374, 52235, 10017, 32790, 42670, 6321, 7695, 105210, 1248, 4959, 124020,
            "beccaeb9e9f3120777960955567abc9fe50d09b5435c0cbcdebeca31a7d2fea5",
            "d575e4eaef3351412c00cb0a0c6f6f6e6d4d8c9de370532716a9b66214df824a",
            "e165a78ca71b92c74bf2ed3968618955cffa2b3bf198dcc340efd1d241f03ee7"),
        new("kon", 1203000, 1248, 33993, 4678, 25640, 30278, 4263, 5511, 69760, 998, 3529, 109600,
            "7a9bea177e188d547d7d3ef8f66915cc563327710ead979f7a34949ce830b813",
            "a33e8608a0dd808a81f0e0e53eaf3b5311d32aaa9e20fb342489e2ace3cc4ade",
            "bc155c58c88670f7b3f541ef0a57ae1f1317951c6d68f664a8489bee7d896093"),
        new("lon", 1800034, 1162, 55188, 8525, 35009, 43488, 6330, 7492, 104565, 1105, 4219, 136590,
            "1be229099c5a4444f19459dfe66dc69cd0aa2ad565a8f38f01462c516ee91abd",
            "2cd1f7e4022d5b025e4d8c8d32f4cd456f207f64834d52ecc4feff0c75aeb1cb",
            "de330c59d280eb5cb3912e57ba8dddf00efebe235811f6b154661064895133f4"),
        new("motox", 996548, 368, 25769, 11207, 20595, 31802, 3432, 3800, 65250, 368, 2086, 60716,
            "d97bc99f1e89adb3c3f0a12f47ec29147f54849e88ab595fbf8e954c9716e564",
            "af161fdeb51abfd0f1f7ce8dfc99233fc987eb88d6a2eae88c854b91373a2a1e",
            "d14588b264b30a6e64bbf366ead99469451c5e4fadf781c858694702bfc3c4e4"),
        new("sch", 1735572, 1047, 50859, 10939, 34277, 45076, 6307, 7354, 100654, 952, 2937, 144028,
            "b8823e65595810039125f5ad39442ca43664437b8c4568673d6abb48bbd67a50",
            "710738ca519f60cb6b16443624edc4f39a1d81f41198b68e4166dda0147aeb1c",
            "94370eb6d4b35b4722e7e70ae71b7e322612169655eebbba2767c83ff0fd0333"),
        new("sf2", 1833172, 1058, 52187, 12900, 35015, 47863, 6839, 7897, 114074, 950, 3841, 139054,
            "9683f31996f9b730ba702abc27e8125e2bf084f9f0f188ad1d6ab30f959ab257",
            "bb5df6bf07827d3f842dcd39848181e47c6bacbda4c73b436701c9c92896b5b8",
            "f983b4510583aa14fbe7391606fdadf248dfe6b74467e7c2dab6a0110b219682"),
        new("sk4ed2_shell", 37174, 340, 309, 0, 213, 213, 29, 369, 443, 340, 759, 18307,
            "6477704393a8b761c757d62046e2ca5a434a722434ab50e541ce9d72e11bc2f6",
            "0e731df496dcf8fdcf60e3b1170bc2dbe92b82318dc3581a58b030b944cc9fb3",
            "751c6b443de465b62ac4521bffccaba978b393319c2a4377abb94e106cdd6dd8"),
        new("sk4ed2", 696388, 215, 18718, 12048, 7036, 19072, 2398, 2613, 45806, 215, 1055, 55904,
            "e055accfeb395a43e0f480ceaf1247dbb87609c2120feef342ed7593dfe74e30",
            "23abffd62823cb8e2a3e7e8780ddbea5a25263b975d5d2d612ae109fce2cbfbb",
            "92dd17137453f9d371fe3bf9b52a097f47cfa00c8b160e10230d2971fcece4ab"),
        new("sk4ed_shell", 173304, 241, 5017, 1943, 1751, 3685, 489, 730, 8912, 241, 747, 18827,
            "6b6dc230c9102fb265e3bcdee25274fde8f4d5fedd53908e6ae2eff294363857",
            "c953516d7fc9a819b6e5d56258c5712e4307ddeffbab7bfb21c07c9ca5ca4dac",
            "fbd30c34e339a1f4999065cd62a62db9a3f83231809a977e058ac0c7ebf86430"),
        new("sk4ed", 696388, 215, 18718, 12048, 7036, 19072, 2398, 2613, 45806, 215, 1057, 56028,
            "be45723242fe6c899498886aab6dafa079f7b0fc75cbd5e61da483fa6ba12120",
            "19899c0837a296661bc9509647879f5de7b02e03300e994cb624f5430c4eccba",
            "798363438c8c4ce89b86cf4acd5e0e24786d1fdce1377f306d7c16d9b016267a"),
        new("skateshop", 708658, 259, 18161, 11151, 8573, 19674, 2683, 2942, 48653, 257, 698, 39795,
            "17dbf894768a489a89c21bb92cb94fba449c04e7e90239738a5477cda956029a",
            "348cf003cc6e1f0ae7a003cfbd33c85f4d32554587a0d731fdbb92b108d0121b",
            "7759e3ec593adcb208a9493465c1e07c9e8d915431a54f509c3503cc9d68c643"),
        new("zoo", 1712266, 951, 49620, 10229, 32142, 42316, 6802, 7753, 106835, 777, 2953, 135653,
            "83d4a309f473793a659c4381dbd554e84c8148467b5d50d4f7320b129ed46a2e",
            "78f5379d4e367088dfa30397aafd90d58914a7c2f773a484d8f986698f22eab8",
            "80c33c1e5637514c43abb2ec6222670da2188a2bddbda2e675763bc3b67c148c")
    ];

    [CorpusFact]
    public void Corpus_AllFifteenPackagesPinCompleteV8TopologyBspAndSourceFields()
    {
        var root = RequireRoot();
        var inventory = Directory.EnumerateFiles(Path.Combine(root, "pre"))
            .Where(static path => path.EndsWith("col.pre", StringComparison.OrdinalIgnoreCase))
            .Select(static path => Path.GetFileName(path).ToLowerInvariant())
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Fixtures.Select(static f => f.Owner + "col.pre").Order(StringComparer.Ordinal), inventory);

        long bytes = 0, objects = 0, vertices = 0, faces = 0, emitted = 0, branches = 0, leaves = 0, references = 0;
        foreach (var fixture in Fixtures)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var data = ReadCollision(root, fixture);
            var scene = ColFile.Parse(data);
            Assert.Equal(8, scene.Version);
            Assert.Equal(fixture.Objects, scene.Objects.Length);
            Assert.Equal(fixture.Vertices, scene.TotalVertices);
            Assert.Equal(fixture.LargeFaces + fixture.SmallFaces, scene.TotalTriangles);
            Assert.Equal(fixture.EmittedTriangles, CountEmitted(scene));
            AssertRawFieldsEqualParsed(data, scene);
            AssertBspCountsAndEof(data, fixture);

            // These are complete real BSP trees, not geometry-only prefixes.
            Assert.Throws<InvalidDataException>(() => ColFile.Parse(data[..^2]));
            var trailing = new byte[data.Length + 2];
            data.CopyTo(trailing, 0);
            Assert.Throws<InvalidDataException>(() => ColFile.Parse(trailing));

            bytes += data.Length;
            objects += scene.Objects.Length;
            vertices += scene.TotalVertices;
            faces += scene.TotalTriangles;
            emitted += CountEmitted(scene);
            branches += fixture.BspBranches;
            leaves += fixture.BspLeaves;
            references += fixture.BspReferences;
        }

        Assert.Equal(18_789_082, bytes);
        Assert.Equal(10_766, objects);
        Assert.Equal(538_221, vertices);
        Assert.Equal(486_113, faces);
        Assert.Equal(485_334, emitted);
        Assert.Equal(67_170, branches);
        Assert.Equal(77_936, leaves);
        Assert.Equal(1_143_315, references);
    }

    [CorpusFact]
    public void Corpus_AllRenderObjectsHaveUniqueSameChecksumAndRoundingBoundedCollisionOwners()
    {
        var root = RequireRoot();
        var matched = 0;
        foreach (var fixture in Fixtures)
        {
            var geomData = File.ReadAllBytes(ScenePath(root, fixture.Owner));
            Assert.Equal(fixture.GeomSha256, Sha256(geomData));
            var render = Ps2GeomFile.Parse(geomData);
            var collision = ColFile.Parse(ReadCollision(root, fixture));
            Assert.Equal(fixture.RenderLeaves, render.Leaves.Count);
            Assert.Equal(fixture.RenderVertices, render.Leaves.Sum(static leaf => leaf.Vertices.Length));
            Assert.True(Thps4Ps2CollisionAlignment.Matches(
                geomData, render, collision, out var count, TestContext.Current.CancellationToken), fixture.Owner);
            Assert.Equal(fixture.RenderObjects, count);
            matched += count;
        }

        Assert.Equal(9_545, matched);
    }

    [CorpusFact]
    public void Corpus_CoordinateWitnessRatiosPreserveSimplifiedCollisionAndEmptyObjects()
    {
        var root = RequireRoot();
        var expected = new Dictionary<string, (int Empty, int Exact, int Half, int Full, int Missing)>
        {
            ["alc"] = (166, 160, 361, 361, 54),
            ["cnv"] = (270, 193, 478, 478, 1),
            ["hof"] = (151, 126, 397, 398, 0),
            ["jnk"] = (471, 624, 767, 767, 10),
            ["kon"] = (471, 212, 527, 527, 0),
            ["lon"] = (366, 305, 732, 732, 7),
            ["motox"] = (0, 77, 368, 368, 0),
            ["sch"] = (275, 219, 675, 675, 2),
            ["sf2"] = (218, 323, 728, 728, 4),
            ["sk4ed2_shell"] = (337, 3, 3, 3, 0),
            ["sk4ed2"] = (0, 160, 175, 175, 40),
            ["sk4ed_shell"] = (113, 96, 128, 128, 0),
            ["sk4ed"] = (0, 160, 175, 175, 40),
            ["skateshop"] = (26, 61, 231, 231, 0),
            ["zoo"] = (237, 207, 538, 538, 2)
        };
        foreach (var fixture in Fixtures)
        {
            var raw = File.ReadAllBytes(ScenePath(root, fixture.Owner));
            var render = Ps2GeomFile.Parse(raw);
            var collision = ColFile.Parse(ReadCollision(root, fixture));
            Assert.True(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out _));
            var groups = GroupRenderPositionsByRawObject(raw, render);
            var objects = collision.Objects.ToDictionary(static obj => obj.Checksum);
            var observed = (Empty: 0, Exact: 0, Half: 0, Full: 0, Missing: 0);
            foreach (var (checksum, renderPositions) in groups)
            {
                var obj = objects[checksum];
                if (obj.Vertices.Length == 0 || obj.Faces.Length == 0)
                {
                    observed.Empty++;
                    continue;
                }

                // This independent measurement checks actual production-decoded
                // positions, not GEOM bounding boxes or shared parser output.
                var grid = renderPositions.GroupBy(Cell)
                    .ToDictionary(static group => group.Key, static group => group.Distinct().ToArray());
                var closest = float.PositiveInfinity;
                foreach (var vertex in obj.Vertices)
                {
                    var cell = Cell(vertex);
                    for (var x = -1; x <= 1; x++)
                    {
                        for (var y = -1; y <= 1; y++)
                        {
                            for (var z = -1; z <= 1; z++)
                            {
                                if (!grid.TryGetValue((cell.X + x, cell.Y + y, cell.Z + z), out var points))
                                {
                                    continue;
                                }

                                foreach (var point in points)
                                {
                                    var delta = Vector3.Abs(vertex - point);
                                    closest = MathF.Min(closest, MathF.Max(MathF.Max(delta.X, delta.Y), delta.Z));
                                }
                            }
                        }
                    }

                    if (closest.Equals(0f))
                    {
                        break;
                    }
                }

                if (closest.Equals(0f))
                {
                    observed.Exact++;
                }

                if (closest <= 1f / 32)
                {
                    observed.Half++;
                }

                if (closest <= 1f / 16)
                {
                    observed.Full++;
                }
                else
                {
                    observed.Missing++;
                }
            }

            Assert.Equal(expected[fixture.Owner], observed);
        }

        static (int X, int Y, int Z) Cell(Vector3 value)
        {
            return (
                (int)Math.Floor((double)value.X * 16), (int)Math.Floor((double)value.Y * 16),
                (int)Math.Floor((double)value.Z * 16));
        }
    }

    [CorpusFact]
    public void Corpus_ExactlyThirteenMainSelectionsOwnFifteenOptionalOverlayComponents()
    {
        var root = RequireRoot();
        var candidates = Directory.EnumerateFiles(Path.Combine(root, "Levels"), "*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(29, candidates.Length);
        var accepted = 0;
        var componentCount = 0;
        var dictionaryCount = 0;
        long plainTriangles = 0, overlayTriangles = 0;
        foreach (var path in candidates)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(path);
            var hasOwner = Thps4Ps2LevelManifest.TryResolve(path, out var expectedComposition,
                TestContext.Current.CancellationToken);
            Assert.Equal(hasOwner, CollisionOverlayResolver.HasSupportedCompanion(
                source, source.EntryName, ModelSourceKind.Ps2Geom, TestContext.Current.CancellationToken));
            Assert.Equal(hasOwner, CollisionOverlayResolver.TryReadThps4Ps2Collision(
                source, source.EntryName, TestContext.Current.CancellationToken,
                out var resolved, out var components));
            if (!hasOwner)
            {
                Assert.Null(resolved);
                Assert.Null(components);
                continue;
            }

            accepted++;
            Assert.NotNull(resolved);
            Assert.NotNull(components);
            Assert.NotNull(expectedComposition);
            var entry = expectedComposition.ManifestEntry;
            var expectedOwners = entry.OuterShellName == null
                ? new[] { entry.LevelName }
                : new[] { entry.LevelName, entry.OuterShellName };
            Assert.Equal(expectedOwners.Select(static value => value.ToLowerInvariant()),
                components.Select(static component => component.OwnerName.ToLowerInvariant()));
            foreach (var component in components)
            {
                var fixture = Fixtures.Single(f =>
                    f.Owner.Equals(component.OwnerName, StringComparison.OrdinalIgnoreCase));
                Assert.Equal($"{fixture.Owner}col.pre::Levels/{fixture.Owner}/{fixture.Owner}.col.ps2",
                    component.CompanionName, true);
                Assert.Equal(fixture.RenderObjects, component.MatchedRenderObjects);
                Assert.Equal(fixture.EmittedTriangles, CountEmitted(component.Scene));
                Assert.Equal(entry.OuterShellName != null && component.OwnerName.Equals(entry.LevelName,
                    StringComparison.OrdinalIgnoreCase), component.IsDictionary);
                if (component.IsDictionary)
                {
                    dictionaryCount++;
                }
            }

            componentCount += components.Count;

            var parser = new MeshModelParser();
            var plain = Parse(parser, source, false);
            var overlaid = Parse(parser, source, true);
            Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal(plain.Textures.Count, overlaid.Textures.Count);
            Assert.Equal(plain.Materials.Count + components.Count, overlaid.Materials.Count);
            Assert.Equal(plain.Meshes.Count + components.Count, overlaid.Meshes.Count);
            Assert.Equal(plain.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>().Single(),
                overlaid.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>().Single());
            var overlays = overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().ToArray();
            var provenance = overlaid.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>().ToArray();
            Assert.Equal(components.Count, overlays.Length);
            Assert.Equal(components.Count, provenance.Length);
            for (var index = 0; index < components.Count; index++)
            {
                // The level's nodes place and hide parts of its own scene, not of the shell around it.
                var shown = index == 0
                    ? LevelParts.Place(components[index].Scene, source, plain, TestContext.Current.CancellationToken)
                    : components[index].Scene;
                Assert.Equal(components[index].CompanionName, overlays[index].CompanionName);
                Assert.Equal(shown.Objects.Length, overlays[index].ObjectCount);
                Assert.Equal(CountEmitted(shown), overlays[index].TriangleCount);
                Assert.Equal(entry.StructureName, provenance[index].StructureName);
                Assert.Equal(components[index].OwnerName, provenance[index].OwnerName);
                Assert.Equal(components[index].IsDictionary, provenance[index].IsDictionary);
                Assert.Equal(components[index].MatchedRenderObjects, provenance[index].MatchedRenderObjects);
            }

            Assert.Equal(plain.TriangleCount + overlays.Sum(static value => value.TriangleCount),
                overlaid.TriangleCount);
            plainTriangles += plain.TriangleCount;
            overlayTriangles += overlays.Sum(static value => value.TriangleCount);
        }

        Assert.Equal(13, accepted);
        Assert.Equal(15, componentCount);
        Assert.Equal(2, dictionaryCount);
        Assert.Equal(762_856, plainTriangles);
        Assert.Equal(427_381, overlayTriangles);
    }

    [Fact]
    public void ShippingEditorLoaderExplicitlyLoadsDictionaryAndSeparateShellNotAPlacedPark()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RequireRoot(), "Scripts", "Levels.qb"));
        Assert.Equal("a04108177ed37a775d8208007fdf3b9bca8aa818ac46e61a2cac72b7a7ad7c81", Sha256(bytes));
        var qb = QbFile.Parse(bytes);
        AssertStatement(qb, 3204, "LoadScene scene Equals Arg level is_dictionary");
        AssertStatement(qb, 3247, "LoadScene scene Equals Arg outer_shell no_supersectors");
        AssertStatement(qb, 4683, "LoadCollision scene Equals Arg level");
        AssertStatement(qb, 4820, "LoadCollision scene Equals Arg outer_shell");
        AssertStatement(qb, 4896, "Arg startup_script");
        // Marker440 is in the non-editor ELSE. Merely rendering the dictionary
        // with its collision does not execute startup_script or reconstruct PRK.
        AssertStatement(qb, 4919, "ParseNodeArray");
    }

    [Theory]
    [InlineData("sk4ed", "sk4ed_shell")]
    [InlineData("sk4ed2", "sk4ed2_shell")]
    public void EditorDictionaryAndShellEachAlignInTheirOwnAuthoredSpace(string main, string shell)
    {
        var root = RequireRoot();
        foreach (var owner in new[] { main, shell })
        {
            var fixture = Fixtures.Single(f => f.Owner == owner);
            var data = File.ReadAllBytes(ScenePath(root, owner));
            var render = Ps2GeomFile.Parse(data);
            var collision = ColFile.Parse(ReadCollision(root, fixture));
            Assert.True(Thps4Ps2CollisionAlignment.Matches(data, render, collision, out var matched, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(collision.Objects.Length, matched);
            // The four editor assets contain no collision-only objects. Unlike
            // several ordinary levels' source objects, their raw COL
            // vertices stay within half a 1/16-unit quantization step of the
            // authored object boxes. This is evidence, not a universal gate.
            foreach (var obj in collision.Objects)
            {
                foreach (var position in obj.Vertices)
                {
                    AssertContained(position, obj.BBoxMin, obj.BBoxMax, 1f / 32f);
                }
            }
        }
    }

    [Fact]
    public void Alignment_AcceptsExactIdentityAndOneUlpButNotTwoUlps()
    {
        var (raw, render, collision) = Synthetic();
        Assert.True(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out var count, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
        Assert.True(Thps4Ps2CollisionAlignment.Matches(raw, render,
            SyntheticCollision(new Vector3(-MathF.BitIncrement(1f), -1, -1)), out _, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render,
            SyntheticCollision(new Vector3(-MathF.BitIncrement(MathF.BitIncrement(1f)), -1, -1)), out count, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData(0, int.MaxValue)] // invalid data base
    [InlineData(16, -1)] // no root
    [InlineData(60, 13)] // transformed object
    [InlineData(60, 4101)] // instanced object
    [InlineData(64, 16)] // child cycle
    [InlineData(64, 17)] // misaligned child
    [InlineData(72, 16)] // sibling cycle
    [InlineData(80, 42)] // wrong owner checksum
    [InlineData(108, 16)] // LOD cycle
    [InlineData(140, 11)] // transformed leaf
    [InlineData(144, int.MaxValue)] // invalid DMA
    [InlineData(160, 42)] // mismatched decoded leaf identity
    public void Alignment_RejectsMalformedTransformedOrWrongOwnerRawTrees(int offset, int value)
    {
        var (raw, render, collision) = Synthetic();
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(offset), value);
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out var count, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, count);
    }

    [Fact]
    public void Alignment_RejectsDuplicateCollisionOwnersNonFinitePositionsAndWrongParsedScene()
    {
        var (raw, render, collision) = Synthetic();
        var duplicate = new ColScene { Version = 8, Objects = [collision.Objects[0], collision.Objects[0]] };
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render, duplicate, out _, cancellationToken: TestContext.Current.CancellationToken));
        var empty = new Ps2GeomScene { Leaves = [] };
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, empty, collision, out _, cancellationToken: TestContext.Current.CancellationToken));
        render.Leaves[0].Vertices[0] = Vertex(new Vector3(float.NaN, 0, 0));
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out _, cancellationToken: TestContext.Current.CancellationToken));
        (raw, render, collision) = Synthetic();
        collision.Objects[0].Vertices[0] = new Vector3(float.PositiveInfinity, 0, 0);
        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out _, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Alignment_CancellationPropagates()
    {
        var (raw, render, collision) = Synthetic();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out _, cancellation.Token));
    }

    [Theory]
    [InlineData(0.03125f, true)]
    [InlineData(0.03126f, false)]
    [InlineData(0.0625f, false)]
    [InlineData(100f, false)]
    public void Alignment_ActualTriangleAnchorUsesInclusiveHalfStepNotHeaderAgreementAlone(float offset, bool accepted)
    {
        var (raw, render, collision) = Synthetic();
        for (var index = 0; index < collision.Objects[0].Vertices.Length; index++)
        {
            collision.Objects[0].Vertices[index] += new Vector3(offset, 0, 0);
        }

        Assert.Equal(accepted, Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out var count, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(accepted ? 1 : 0, count);
    }

    [Fact]
    public void Alignment_MovingDecodedRenderPositionsAlsoInvalidatesCoordinateAnchor()
    {
        var (raw, render, collision) = Synthetic();
        for (var index = 0; index < render.Leaves[0].Vertices.Length; index++)
        {
            render.Leaves[0].Vertices[index] =
                Vertex(render.Leaves[0].Vertices[index].Position + new Vector3(100, 0, 0));
        }

        Assert.False(Thps4Ps2CollisionAlignment.Matches(raw, render, collision, out var count, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, count);
    }

    private static Dictionary<uint, List<Vector3>> GroupRenderPositionsByRawObject(byte[] bytes, Ps2GeomScene render)
    {
        var dataBase = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        var pending = new Stack<(int Offset, uint? Owner)>();
        pending.Push((BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(dataBase)), null));
        var groups = new Dictionary<uint, List<Vector3>>();
        var leafIndex = 0;
        while (pending.Count != 0)
        {
            var current = pending.Pop();
            var offset = dataBase + current.Offset;
            var flags = U32(bytes, offset + 28);
            var owner = (flags & 4) != 0 ? U32(bytes, offset + 48) : current.Owner;
            var child = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 32));
            var sibling = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 40));
            var lod = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 76));
            if (lod != -1)
            {
                pending.Push((lod, current.Owner));
            }

            if (sibling != -1)
            {
                pending.Push((sibling, current.Owner));
            }

            if ((flags & 2) == 0)
            {
                if (child != -1)
                {
                    pending.Push((child, owner));
                }

                continue;
            }

            Assert.NotNull(owner);
            if (!groups.TryGetValue(owner.Value, out var positions))
            {
                positions = [];
                groups.Add(owner.Value, positions);
            }

            positions.AddRange(render.Leaves[leafIndex++].Vertices.Select(static vertex => vertex.Position));
        }

        Assert.Equal(render.Leaves.Count, leafIndex);
        return groups;
    }

    private static void AssertRawFieldsEqualParsed(byte[] data, ColScene scene)
    {
        var vertexBase = (32 + scene.Objects.Length * 64 + 15) & ~15;
        var faceBase = vertexBase + scene.TotalVertices * 16;
        for (var index = 0; index < scene.Objects.Length; index++)
        {
            var obj = scene.Objects[index];
            var header = 32 + index * 64;
            Assert.Equal(U32(data, header), obj.Checksum);
            Assert.Equal(U16(data, header + 4), obj.Flags);
            Assert.Equal(U16(data, header + 6), obj.Vertices.Length);
            Assert.Equal(U16(data, header + 8), obj.Faces.Length);
            Assert.Equal(ReadVector(data, header + 16), obj.BBoxMin);
            Assert.Equal(ReadVector(data, header + 32), obj.BBoxMax);
            var firstVertex = checked((int)U32(data, header + 48));
            for (var vertex = 0; vertex < obj.Vertices.Length; vertex++)
            {
                var offset = vertexBase + (firstVertex + vertex) * 16;
                Assert.Equal(ReadVector(data, offset), obj.Vertices[vertex]);
                for (var channel = 0; channel < 4; channel++)
                {
                    Assert.Equal(data[offset + 12 + channel], obj.VertexColorsRgba[vertex * 4 + channel]);
                }
            }

            var small = data[header + 10] == 1;
            var firstFace = checked((int)U32(data, header + 12));
            for (var face = 0; face < obj.Faces.Length; face++)
            {
                var offset = faceBase + firstFace + face * (small ? 8 : 12);
                var expected = new ColFace(U16(data, offset), U16(data, offset + 2),
                    small ? data[offset + 4] : U16(data, offset + 4),
                    small ? data[offset + 5] : U16(data, offset + 6),
                    small ? data[offset + 6] : U16(data, offset + 8));
                Assert.Equal(expected, obj.Faces[face]);
            }
        }
    }

    private static void AssertBspCountsAndEof(byte[] data, Fixture fixture)
    {
        var tail = ((32 + fixture.Objects * 64 + 15) & ~15)
                   + fixture.Vertices * 16 + fixture.LargeFaces * 12 + fixture.SmallFaces * 8;
        var bytes = checked((int)U32(data, tail));
        Assert.Equal(fixture.BspBranches * 16 + fixture.BspLeaves * 20, bytes);
        Assert.Equal(data.Length, tail + 4 + bytes + fixture.BspReferences * 2);
        var nodeBase = tail + 4;
        var indexBase = nodeBase + bytes;
        var visited = new HashSet<uint>();
        var branches = 0;
        var leaves = 0;
        var depth = 0;
        long references = 0;
        for (var owner = 0; owner < fixture.Objects; owner++)
        {
            var pending = new Stack<(uint Offset, int Depth)>();
            var reached = new HashSet<ushort>();
            pending.Push((U32(data, 32 + owner * 64 + 52), 0));
            var faceCount = U16(data, 32 + owner * 64 + 8);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                Assert.True(visited.Add(node.Offset));
                depth = Math.Max(depth, node.Depth);
                var offset = checked(nodeBase + (int)node.Offset);
                if (data[offset] == 255)
                {
                    leaves++;
                    var count = U16(data, offset + 2);
                    var first = U32(data, offset + 16);
                    references += count;
                    for (var index = 0; index < count; index++)
                    {
                        var face = U16(data, checked(indexBase + ((int)first + index) * 2));
                        Assert.True(face < faceCount);
                        reached.Add(face);
                    }
                }
                else
                {
                    branches++;
                    pending.Push((U32(data, offset + 8), node.Depth + 1));
                    pending.Push((U32(data, offset + 12), node.Depth + 1));
                }
            }

            Assert.Equal(faceCount, reached.Count);
        }

        Assert.Equal(fixture.BspBranches, branches);
        Assert.Equal(fixture.BspLeaves, leaves);
        Assert.Equal(fixture.BspReferences, references);
        Assert.Equal(7, depth);
    }

    private string RequireRoot()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds are unavailable");
        var root = Path.Combine(paths.SampleBuildsDir!, Build, "SKATE4");
        Assert.SkipWhen(!Directory.Exists(root), "THPS4 PS2 final build is unavailable");
        return root;
    }

    private static byte[] ReadCollision(string root, Fixture fixture)
    {
        var package = File.ReadAllBytes(Path.Combine(root, "pre", fixture.Owner + "col.pre"));
        Assert.Equal(fixture.PackageSha256, Sha256(package));
        var bytes = Thps4Ps2CollisionPackage.Read(package,
            $"Levels/{fixture.Owner}/{fixture.Owner}.col.ps2", TestContext.Current.CancellationToken);
        Assert.Equal(fixture.Bytes, bytes.Length);
        Assert.Equal(fixture.PayloadSha256, Sha256(bytes));
        return bytes;
    }

    private static string ScenePath(string root, string owner)
    {
        return Path.Combine(root, "Levels", owner, owner + ".geom.ps2");
    }

    private static ModelDocument Parse(MeshModelParser parser, AssetSource source, bool overlay)
    {
        return parser.Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "thps4_ps2_packaged_collision",
            SourceKind = ModelSourceKind.Ps2Geom,
            IncludeCollisionOverlay = overlay,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static int CountEmitted(ColScene scene)
    {
        return scene.Objects.Sum(static obj => obj.Faces.Count(face =>
            !ModelDocumentGeometryAdapter.IsDegenerate(obj.Vertices[face.V0], obj.Vertices[face.V1],
                obj.Vertices[face.V2])));
    }

    private static void AssertStatement(QbFile qb, int offset, string expected)
    {
        var statement = qb.Tokens.SkipWhile(token => token.Offset != offset)
            .TakeWhile(static token => token.Type is not (QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber))
            .Select(token =>
                token.Type == QbTokenType.Name ? qb.ResolveName(token.NameChecksum) : token.Type.ToString());
        Assert.Equal(expected, string.Join(' ', statement));
    }

    private static void AssertContained(Vector3 p, Vector3 min, Vector3 max, float allowance)
    {
        Assert.InRange(p.X, min.X - allowance, max.X + allowance);
        Assert.InRange(p.Y, min.Y - allowance, max.Y + allowance);
        Assert.InRange(p.Z, min.Z - allowance, max.Z + allowance);
    }

    private static (byte[] Raw, Ps2GeomScene Render, ColScene Collision) Synthetic()
    {
        var bytes = new byte[224];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 16);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        foreach (var offset in new[] { 32, 112 })
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 12), 2);
            for (var axis = 0; axis < 3; axis++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 16 + axis * 4), 1);
            }

            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 40), -1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 76), -1);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 5);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(64), 96);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 0x12345678);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(140), 3);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(144), 176);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(160), 0x87654321);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(192), 1);
        var collision = SyntheticCollision(new Vector3(-1));
        var render = new Ps2GeomScene
        {
            Leaves =
            [
                new Ps2GeomLeaf
                {
                    Checksum = 0x87654321, Flags = 3, BoundingSphere = new Vector4(0, 0, 0, 2),
                    Vertices = collision.Objects[0].Vertices.Select(Vertex).ToArray()
                }
            ]
        };
        return (bytes, render, collision);
    }

    private static ColScene SyntheticCollision(Vector3 min)
    {
        return new ColScene
        {
            Version = 8,
            Objects =
            [
                new ColObject
                {
                    Checksum = 0x12345678, Flags = 0, BBoxMin = min, BBoxMax = Vector3.One,
                    Vertices = [new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(0, 0, 1)],
                    Faces = [new ColFace(0, 0, 0, 1, 2)], Intensities = [255, 255, 255]
                }
            ]
        };
    }

    private static Ps2Vertex Vertex(Vector3 position)
    {
        return new Ps2Vertex(
            position, Vector3.UnitY, 128, 128, 128, 128, 0, 0, false, false, false, false);
    }

    private static ushort U16(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));
    }

    private static uint U32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }

    private static Vector3 ReadVector(byte[] bytes, int offset)
    {
        return new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 8)));
    }

    private static string Sha256(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed record Fixture(
        string Owner,
        int Bytes,
        int Objects,
        int Vertices,
        int LargeFaces,
        int SmallFaces,
        int EmittedTriangles,
        int BspBranches,
        int BspLeaves,
        int BspReferences,
        int RenderObjects,
        int RenderLeaves,
        int RenderVertices,
        string PackageSha256,
        string PayloadSha256,
        string GeomSha256);
}