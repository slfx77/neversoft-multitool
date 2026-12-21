using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps3Ps2LevelCompositionTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    private static readonly int[] FoundryUntexturedFaces = [8, 154, 618, 155];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExportedSceneRetainsOnlyAuthoredClipAndRestartData(bool authored)
    {
        var document = new ModelDocument { Name = "level", SourceKind = ModelSourceKind.RenderWareBsp };
        document.Materials.Add(new RenderMaterial { Name = "stone" });
        RwBspGeometryWriter.PopulateRwBsp(document, World("stone"), null, cancellationToken: TestContext.Current.CancellationToken);
        document.NativeMetadata.Add(new Thps3Ps2LevelCompositionMetadata(
            "Test level", "Load_Test", "Levels/Test/Test.bsp", null, 0)
        {
            ClipDistances = authored ? new Thps3Ps2ClipDistances(12, 20000) : null,
            NodeArrayAssetPath = "Levels/Test/Test.qb",
            PlayerOneRestart = authored ? new Thps3Ps2ParkRestart(
                "start", 0xABCDEF01, new Vector3(1, -2, 3), new Vector3(0, .25f, 0)) : null
        });
        var (bytes, _) = ModelExportService.BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var glbStream = new MemoryStream(bytes);
        var glb = SharpGLTF.Schema2.ModelRoot.ReadGLB(glbStream);
        Assert.Empty(glb.LogicalCameras);
        var level = Assert.IsType<JsonObject>(glb.DefaultScene.Extras!["neversoftThps3Ps2Level"]);
        Assert.Equal("Load_Test", level["loadScriptName"]!.GetValue<string>());
        Assert.Equal("Levels/Test/Test.qb", level["nodeArrayAssetPath"]!.GetValue<string>());
        if (authored)
        {
            Assert.Equal(12f, level["nearClipDistance"]!.GetValue<float>());
            Assert.Equal(20000f, level["farClipDistance"]!.GetValue<float>());
            var start = level["playerOneRestart"]!;
            Assert.Equal(0xABCDEF01u, start["nameChecksum"]!.GetValue<uint>());
            Assert.Equal(-2f, start["position"]![1]!.GetValue<float>());
            Assert.Equal(.25f, start["anglesRadians"]![1]!.GetValue<float>());
        }
        else
        {
            Assert.False(level.ContainsKey("nearClipDistance"));
            Assert.False(level.ContainsKey("farClipDistance"));
            Assert.False(level.ContainsKey("playerOneRestart"));
        }
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "level.blend");
        payload.Position = 0;
        using var package = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifest = package.GetEntry("manifest.json")!.Open();
        Assert.True(JsonNode.DeepEquals(level, JsonNode.Parse(manifest)!["NativeMetadata"]![0]));
    }

    [Fact]
    public void Writer_AppendsMaterialWindowsAndTagsOnlySkyPrimitives()
    {
        var sky = World("sky_texture");
        var level = World("level_texture");
        var requested = new List<string>();
        MeshNamedTextureResolver resolver = name =>
        {
            requested.Add(name);
            return null;
        };
        var document = new ModelDocument { Name = "level", SourceKind = ModelSourceKind.RenderWareBsp };
        document.Materials.Add(new RenderMaterial { Name = "sky" });
        document.Materials.Add(new RenderMaterial { Name = "level" });

        RwBspGeometryWriter.PopulateRwBsp(
            document, sky, resolver, 0, "sky__", new PsxSkyRenderMetadata(), "sky__");
        RwBspGeometryWriter.PopulateRwBsp(
            document, level, resolver, 1, textureNamePrefix: "level__");

        Assert.Equal(2, document.TriangleCount);
        Assert.Equal(2, document.Meshes.Count);
        Assert.Equal(0, Assert.Single(document.Meshes[0].Primitives).MaterialIndex);
        Assert.Equal(1, Assert.Single(document.Meshes[1].Primitives).MaterialIndex);
        Assert.StartsWith("sky__", document.Meshes[0].Name, StringComparison.Ordinal);
        Assert.False(document.Meshes[1].Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Single(document.Meshes[0].Primitives[0].NativeMetadata.OfType<PsxSkyRenderMetadata>());
        Assert.Empty(document.Meshes[1].Primitives[0].NativeMetadata.OfType<PsxSkyRenderMetadata>());
        Assert.Equal(["sky_texture", "level_texture"], requested);
    }

    [Fact]
    public void Writer_EmitsAuthoredUntexturedSkyButStillOmitsDevMaterials()
    {
        var sky = World(null);
        var dev = World("wire");
        var document = new ModelDocument { Name = "sky", SourceKind = ModelSourceKind.RenderWareBsp };
        document.Materials.Add(new RenderMaterial { Name = "untextured" });
        document.Materials.Add(new RenderMaterial { Name = "wire" });

        RwBspGeometryWriter.PopulateRwBsp(
            document,
            sky,
            null,
            0,
            "sky__",
            new PsxSkyRenderMetadata(),
            includeUntexturedMaterials: true);
        RwBspGeometryWriter.PopulateRwBsp(
            document,
            dev,
            null,
            1,
            "dev__",
            includeUntexturedMaterials: true);

        Assert.Single(document.Meshes.SelectMany(static mesh => mesh.Primitives));
        Assert.Single(document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxSkyRenderMetadata>());
    }

    [Fact]
    public void LegacyWriterRetainsFacesAndSkyTagsWhenOnlySomeSecondaryUvsAreUsable()
    {
        var world = World("floor");
        world.Sections[0] = new RwBspSection
        {
            MatListWindowBase = 0,
            Vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One, Vector3.UnitZ],
            Normals = null, Colors = null, UVs = null,
            SecondaryUVs = [Vector2.One, Vector2.UnitY, Vector2.UnitX, new(float.PositiveInfinity, 0f)],
            Triangles = [new(0, 1, 2, 0), new(3, 3, 0, 0), new(0, 3, 2, 0), new(0, 1, 4, 0), new(2, 1, 0, 0)]
        };
        var document = new ModelDocument { Name = "sky", SourceKind = ModelSourceKind.RenderWareBsp };
        var sky = new PsxSkyRenderMetadata();
        RwBspGeometryWriter.PopulateRwBsp(document, world, null, primitiveMetadata: sky);
        var primitives = Assert.Single(document.Meshes).Primitives;
        Assert.Equal(4, document.TriangleCount);
        Assert.Equal(new[] { 1, 2, 1 }, primitives.Select(p => p.TriangleCount));
        Assert.All(primitives, p => Assert.Same(sky, Assert.Single(p.NativeMetadata)));
        Assert.Equal(new[] { Vector2.One, Vector2.UnitY, Vector2.UnitX }, primitives[0].SecondaryTexCoords);
        Assert.Null(primitives[1].SecondaryTexCoords);
        Assert.Equal(new[] { Vector2.UnitX, Vector2.UnitY, Vector2.One }, primitives[2].SecondaryTexCoords);
    }

    [Theory]
    [InlineData(true, false, false, 1)]
    [InlineData(false, false, false, 0)]
    [InlineData(true, true, false, 0)]
    [InlineData(true, false, true, 0)]
    public void Writer_IncludesUntexturedLevelFaceOnlyWhenItsDrawBatchMatches(bool submitted, bool alias,
        bool missingTextureName, int expectedFaces)
    {
        var world = RwNeversoftMaterialFixture.ParseBspDraw(submitted, alias, missingTextureName);
        var material = Assert.Single(world.Materials);
        Assert.Null(material.TextureName);
        Assert.NotNull(material.NeversoftMaterial);
        Assert.Equal(!alias, world.HasIndependentMaterialTable);
        Assert.Equal(missingTextureName ? 1 : 0, material.BspTextureFlag);
        var document = new ModelDocument { Name = "world", SourceKind = ModelSourceKind.RenderWareBsp };
        RwBspGeometryWriter.PopulateRwBsp(document, world, null);
        Assert.Equal(expectedFaces, document.TriangleCount);
    }

    [CorpusFact]
    public void Corpus_AllThirteenAuthoredMainLevelsComposeWithExactSkyPolicy()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THPS3 PS2 build is not available");
        Assert.True(Thps3Ps2LevelManifest.TryParse(
            QbFile.Parse(manifest), out var entries));
        var skate3 = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
        var pre = Path.Combine(skate3, "pre");
        var allBsp = Directory.EnumerateFiles(pre, "*", SearchOption.AllDirectories)
            .Where(static path => Path.GetExtension(path).Equals(".bsp", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var mains = allBsp
            .Where(path => Thps3Ps2LevelManifest.TryResolve(path, out _))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(13, mains.Length);

        var parser = new MeshModelParser();
        var composedSkies = 0;
        var authoredBackdrops = 0;
        foreach (var main in mains)
        {
            var source = new FileSystemAssetSource(main);
            var document = parser.Parse(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = Path.GetFileNameWithoutExtension(main),
                SourceKind = ModelSourceKind.RenderWareBsp
            });

            var composition = Assert.Single(
                document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>());
            var expected = Assert.Single(entries,
                entry => entry.LevelAssetPath.Equals(composition.LevelAssetPath,
                    StringComparison.OrdinalIgnoreCase));
            Assert.Equal(expected.SkyAssetPath, composition.SkyAssetPath, true);
            Assert.Equal(expected.ClipDistances, composition.ClipDistances);
            Assert.NotEmpty(document.Meshes);
            var submittedTriangles = Path.GetFileNameWithoutExtension(source.EntryName).ToLowerInvariant() switch
            {
                "burn" => 4_575,
                "foun" => 38_282,
                "shp" => 35_704,
                "tut" => 12_539,
                "ware" => 2_644,
                _ => 0
            };
            if (submittedTriangles > 0)
            {
                AssertStaticSubmission(document, submittedTriangles);
            }
            else
            {
                Assert.Null(Assert.IsType<RenderWareBspNativeSource>(document.NativeSource).LoadedDraws);
            }
            Assert.All(document.Meshes.SelectMany(static mesh => mesh.Primitives), primitive =>
                Assert.InRange(primitive.MaterialIndex, 0, document.Materials.Count - 1));

            var skyPrimitives = document.Meshes
                .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                .SelectMany(static mesh => mesh.Primitives)
                .ToArray();
            if (expected.SkyAssetPath == null)
            {
                Assert.Empty(skyPrimitives);
            }
            else
            {
                Assert.True(skyPrimitives.Length > 0,
                    $"{expected.DisplayName} authored {expected.SkyAssetPath}, but emitted no sky primitives");
                Assert.All(skyPrimitives, primitive =>
                    Assert.Single(primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>()));
                composedSkies++;
            }

            var backdrops = document.NativeMetadata.OfType<PsxSkyBackdropMetadata>().ToArray();
            if (expected.BackgroundColor.HasValue)
            {
                Assert.Equal(expected.BackgroundColor.Value, Assert.Single(backdrops).SkyColor);
                authoredBackdrops++;
            }
            else
            {
                Assert.Empty(backdrops);
            }
        }

        Assert.Equal(11, composedSkies);
        Assert.Equal(11, authoredBackdrops);
    }

    private static void AssertStaticSubmission(ModelDocument document, int expectedTriangles)
    {
        var source = Assert.IsType<RenderWareBspNativeSource>(document.NativeSource);
        var primitives = Assert.Single(document.Meshes, mesh => mesh.Name == "level").Primitives;
        var firstMaterial = source.Sky?.World.Materials.Length ?? 0;
        Assert.Equal(expectedTriangles, primitives.Sum(p => p.TriangleCount));
        if (document.Name.Equals("Foun", StringComparison.OrdinalIgnoreCase))
        {
            var untextured = primitives.Where(p => document.Materials[p.MaterialIndex].Name == "rw_material")
                .GroupBy(p => p.MaterialIndex).OrderBy(g => g.Key);
            Assert.Equal(FoundryUntexturedFaces, untextured.Select(g => g.Sum(p => p.TriangleCount)));
            Assert.Equal(35_767, primitives.Where(p => p.SecondaryTexCoords is not null).Sum(p => p.TriangleCount));
        }
        Assert.NotNull(source.LoadedDraws);
        using var actual = primitives.SelectMany(p => p.Indices.Select(i => (Primitive: p, Index: i))).GetEnumerator();
        foreach (var bucket in source.LoadedDraws)
        {
            // What adds or subtracts carries the strength of its color in alpha.
            var coverage = (uint)bucket.Material.MaterialIndex < (uint)source.World.Materials.Length &&
                           RwGeometryWriter.AddsOrSubtracts(source.World.Materials[bucket.Material.MaterialIndex]);
            foreach (var batch in bucket.Batches)
            {
                for (var corner = 0; corner < batch.TriangleCorners.Length; corner++)
                {
                    Assert.True(actual.MoveNext());
                    var (primitive, index) = actual.Current;
                    var point = batch.GetVertexIndex(corner);
                    Assert.Equal(firstMaterial + bucket.Material.MaterialIndex, primitive.MaterialIndex);
                    Assert.Equal(batch.Sector.Vertices[point], primitive.Vertices[index].Position);
                    Assert.Equal(batch.Sector.UVs![point], primitive.Vertices[index].TexCoord);
                    var color = RwGeometryWriter.ToColor(batch.Sector.Colors![point]);
                    Assert.Equal(coverage ? RwGeometryWriter.AsBlendCoverage(color) : color, primitive.Vertices[index].Color);
                    if (primitive.SecondaryTexCoords is { } uv)
                    {
                        Assert.Equal(batch.Sector.SecondaryUVs![point], uv[index]);
                    }
                }
            }
        }
        Assert.False(actual.MoveNext());
    }

    [CorpusFact]
    public void Corpus_TutorialsExceptionalSkyExportsAComposedGlb()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THPS3 PS2 build is not available");
        var skate3 = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
        var tut = Directory.EnumerateFiles(Path.Combine(skate3, "pre"), "Tut.bsp",
                SearchOption.AllDirectories)
            .Single(path => path.Replace('\\', '/').EndsWith("/Levels/Tut/Tut.bsp",
                StringComparison.OrdinalIgnoreCase));
        var source = new FileSystemAssetSource(tut);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "Tut",
            SourceKind = ModelSourceKind.RenderWareBsp
        });

        var composition = Assert.Single(
            document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>());
        Assert.Equal("Levels/Sk3Ed_Bch_Sky/Sk3Ed_Bch_Sky.bsp",
            composition.SkyAssetPath, true);
        Assert.Contains(document.Meshes,
            static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));

        var (glb, triangles) = ModelExportService.BuildGlbBytes(document);
        Assert.NotNull(glb);
        Assert.Equal(document.TriangleCount, triangles);
        Assert.True(glb.Length > 1_000_000);
    }

    [CorpusFact]
    public void Corpus_MalformedAuthoredSkyFailsOpenToStandaloneMain()
    {
        var manifest = FindShippingManifest();
        Assert.SkipWhen(manifest == null, "THPS3 PS2 build is not available");
        var sourceSkate3 = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName;
        var sourcePre = Path.Combine(sourceSkate3, "pre");
        var sourceMain = Directory.EnumerateFiles(sourcePre, "Can.bsp", SearchOption.AllDirectories)
            .Single(path => path.Replace('\\', '/').EndsWith("/Levels/Can/Can.bsp",
                StringComparison.OrdinalIgnoreCase));

        using var temp = new TempDirectory();
        var skate3 = Path.Combine(temp.Path, "SKATE3");
        var copiedManifest = Path.Combine(skate3, "Scripts", "levels.qb");
        var copiedMain = Path.Combine(skate3, "pre", "Can", "Levels", "Can", "Can.bsp");
        var malformedSky = Path.Combine(
            skate3, "pre", "CanSky", "Levels", "Can_Sky", "Can_Sky.bsp");
        CopyFile(manifest, copiedManifest);
        CopyFile(sourceMain, copiedMain);
        Directory.CreateDirectory(Path.GetDirectoryName(malformedSky)!);
        File.WriteAllBytes(malformedSky, [0x0B, 0x00, 0x00, 0x00]);

        Assert.True(Thps3Ps2LevelManifest.TryResolve(copiedMain, out _));
        var source = new FileSystemAssetSource(copiedMain);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "Can",
            SourceKind = ModelSourceKind.RenderWareBsp
        });

        Assert.NotEmpty(document.Meshes);
        Assert.DoesNotContain(document.Meshes,
            static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Empty(document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>());
    }

    private string? FindShippingManifest()
    {
        var candidates = paths.FindSampleFiles(Build, "levels.qb")
            .Where(path => path.Replace('\\', '/').EndsWith("/SKATE3/Scripts/levels.qb",
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static RwBspWorld World(string? texture, RwNeversoftMaterialData? program = null, RwBinMesh? draw = null)
    {
        return new RwBspWorld
        {
            FormatFlags = 0,
            TotalTriangles = 1,
            TotalVertices = 3,
            Materials =
            [
                new RwMaterial
                {
                    TextureName = texture,
                    NeversoftMaterial = program,
                    MaskName = null,
                    R = 255,
                    G = 255,
                    B = 255,
                    A = 255
                }
            ],
            Sections =
            [
                new RwBspSection
                {
                    MatListWindowBase = 0,
                    SourceBinMesh = draw,
                    Vertices =
                    [
                        Vector3.Zero,
                        Vector3.UnitX,
                        Vector3.UnitY
                    ],
                    UVs =
                    [
                        Vector2.Zero,
                        Vector2.UnitX,
                        Vector2.UnitY
                    ],
                    Normals = null,
                    Colors = null,
                    Triangles = [new RwTriangle(0, 1, 2, 0)]
                }
            ]
        };
    }

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = Directory.CreateTempSubdirectory("nmt-thps3-bsp-").FullName;
        }

        internal string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, true);
                }
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}
