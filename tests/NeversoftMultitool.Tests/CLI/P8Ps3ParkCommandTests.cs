// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8Ps3ParkCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task SkateShopInteriorCameraReachesTheNativeRendererInOriginalCoordinates()
    {
        var package = paths.FindSampleFile("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)", "z_skateshop.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Skate Shop package is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = MeshRenderCommand.Create((options, _, _) =>
        {
            var requested = Assert.IsType<MeshRenderPerspective>(options.NativeCamera);
            var plan = requested.PrepareNativeLevel(P8Ps3ParkSceneAdapter.SourceFormat);
            Assert.Equal(new Vector3(13.65f, 1.58f, -2.15f), plan.Camera.Pose.Position);
            Assert.InRange(Vector3.Distance(Vector3.Normalize(requested.Target - requested.Eye),
                plan.Camera.Pose.Forward), 0f, 0.000001f);
            Assert.Equal((960, 540), (plan.Width, plan.Height));
            Assert.Equal(0.06, plan.Camera.Lens.SourceNear);
            Assert.Throws<ArgumentException>(() => requested.PrepareNativeLevel("PS3 prop"));
            return Task.CompletedTask;
        }, output).Parse([package!, "--camera-eye=13.65,1.58,-2.15", "--camera-target=11.25,1.35,3.35",
            "--camera-fov=60", "--camera-size=960x540"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CollisionOverlayForwardsOptInAndRejectsWorldzoneAndAnimationCapture()
    {
        const string prefix = "nmt-p8-ps3-collision-options-";
        var root = Directory.CreateTempSubdirectory(prefix);
        try
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var ps3Scene = Path.Combine(root.FullName, "bedroom.mdl.ps3");
            var animationSource = Path.Combine(root.FullName, "original.ska");
            File.WriteAllBytes(ps3Scene, [1]);
            File.WriteAllBytes(animationSource, [1]);
            var requests = 0;
            var command = MeshRenderCommand.Create((options, _, _) =>
            {
                Assert.True(options.IncludeCollisionOverlay);
                requests++;
                return Task.CompletedTask;
            }, output);
            var invocation = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
            var token = TestContext.Current.CancellationToken;
            var valid = command.Parse([ps3Scene, "--collision-overlay"]);
            Assert.Empty(valid.Errors);
            Assert.Equal(0, await valid.InvokeAsync(invocation, token));

            var worldzone = command.Parse([Path.Combine(root.FullName, "zone.pak.ps2"), "--collision-overlay"]);
            Assert.Empty(worldzone.Errors);
            Assert.Equal(1, await worldzone.InvokeAsync(invocation, token));
            var animation = command.Parse([ps3Scene, "--collision-overlay", "--animation", animationSource]);
            Assert.Empty(animation.Errors);
            Assert.Equal(1, await animation.InvokeAsync(invocation, token));
            Assert.Equal(1, requests);
            Assert.Contains(MeshRenderCommand.CollisionOverlayRequiresPs3Park, output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    [CorpusFact]
    public async Task OriginalInstallListsNamedParksAndKeepsTheDirectSlumsPackageSelection()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_ghetto.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Slums package is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var token = TestContext.Current.CancellationToken;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var result = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(result == 0, error.ToString());
        Assert.Collection(output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries),
            row => Assert.StartsWith("Skate Park\tz_cretepark\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Slums\tz_ghetto\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Z_Skateshop\tz_skateshop\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Cartoon\tz_cartoon\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Capitol\tz_center\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Factory\tz_factory\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Funpark\tz_funpark\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Suburbia\tz_houses\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("City Park\tz_citypark\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("School (Exterior)\tz_outschool\t", row, StringComparison.Ordinal));

        var project8Bedroom = Path.Combine(Path.GetDirectoryName(package!)!, "z_bedroom.pak.ps3");
        Assert.True(File.Exists(project8Bedroom));
        Assert.False(NamedParkRenderInput.IsScenePackage(project8Bedroom, token));
        Assert.True(NamedParkRenderInput.IsScenePackage(package!, token));
        Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(package!, "Skate Park", token));
        var (scene, archive, inputs, psp) = NamedParkRenderInput.Open(package!, null, token);
        await using var owner = inputs;
        Assert.Null(psp);
        Assert.NotNull(archive);
        var main = Assert.IsType<ArchiveAssetSource>(scene);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x262CFA5Au, main.Entry.PakFullNameChecksum);
    }

    [CorpusFact]
    public async Task CartoonUsesTheOriginalSceneAndProjectsTheOwnedDiffuseTextures()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_cartoon.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Cartoon package is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(install, "Cartoon", token);
        await using var owner = inputs;
        Assert.Equal(0x7DD3D71Du, Assert.IsType<ArchiveAssetSource>(source).Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_cartoon",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });

        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(original.IsP8Ps3Park);
        Assert.Equal(1090, original.Scene.Sectors.Sum(sector => sector.Meshes.Length));
        Assert.Equal(53430, original.Scene.Sectors.Sum(sector => sector.Meshes.Sum(mesh => mesh.FaceIndices.Length / 3)));
        var usedMaterials = original.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .Select(mesh => mesh.MaterialChecksum).ToHashSet();
        var bindings = original.Scene.Materials.Select((material, index) => (material, index))
            .Where(item => usedMaterials.Contains(item.material.Checksum) && item.material.Passes[0].TextureChecksum != 0)
            .Select(item => (item.index, Checksum: item.material.Passes[0].TextureChecksum)).ToArray();
        Assert.Equal(147, bindings.Select(binding => binding.Checksum).Distinct().Count());
        Assert.All(bindings, binding =>
        {
            var index = Assert.IsType<int>(document.Materials[binding.index].TextureIndex);
            var texture = document.Textures[index];
            Assert.Equal(binding.Checksum, texture.NativeChecksum);
            Assert.NotNull(texture.PngBytes);
            Assert.NotEmpty(texture.PngBytes);
        });
    }

    [CorpusFact]
    public async Task SkateShopOverlayUsesItsOwnedCollisionInTheLevelCoordinateSpace()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_skateshop.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Skate Shop package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Z_Skateshop", token);
        await using var owner = inputs;
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(source, source.EntryName, ModelSourceKind.XbxScene, token));

        const float scale = 2f;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_skateshop",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = true,
            WorldzoneScale = scale,
            CancellationToken = token
        });

        var overlay = Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(129, overlay.ObjectCount);
        Assert.Equal(5150, overlay.TriangleCount);
        var overlayMesh = Assert.Single(document.Meshes, mesh => mesh.Name == CollisionGeometryWriter.OverlayName);
        var primitive = Assert.Single(overlayMesh.Primitives);
        Assert.Equal(4090, primitive.Vertices.Length);
        Assert.Equal(overlay.TriangleCount, primitive.TriangleCount);
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        var renderPositions = native.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .SelectMany(mesh => mesh.Vertices).Select(vertex => vertex.Position * scale).ToHashSet();
        Assert.All(primitive.Vertices, vertex => Assert.Contains(vertex.Position, renderPositions));
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        Assert.Contains(preview.Meshes, mesh => mesh.Name == CollisionGeometryWriter.OverlayName);
    }

    [CorpusTheory]
    [InlineData("City Park", "z_citypark", 0xF8F44D9Bu, 968, 41461, 0xA5193BD1u, 0, 2, 0)]
    [InlineData("School (Exterior)", "z_outschool", 0x2D68C9E0u, 941, 40104, 0x259F20B8u, 0x02AA, 9, 4)]
    public async Task RetailRegionKeepsItsAdditionalVertexDeclarations(string name, string zone, uint sceneKey,
        int drawCount, int triangles, uint materialKey, int uvMask, int declarationCount, int secondarySets)
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, zone + ".pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 region package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, name, token);
        await using var owner = inputs;
        Assert.Equal(sceneKey, Assert.IsType<ArchiveAssetSource>(source).Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });

        var nativeScene = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(nativeScene.IsP8Ps3Park);
        var draws = nativeScene.Scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(drawCount, draws.Length);
        Assert.Equal(triangles, draws.Sum(mesh => mesh.FaceIndices.Length / 3));
        var special = draws.Where(mesh => mesh.MaterialChecksum == materialKey && mesh.P8Ps3UvDeclarations == uvMask).ToArray();
        Assert.Equal(declarationCount, special.Length);
        Assert.All(special, mesh => Assert.Equal(secondarySets, mesh.ExtraTexCoords.Length));
    }

    [CorpusFact]
    public async Task SlumsDiffuseCutoutsKeepTheirOriginalReferencesInExportAndNativePreview()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_ghetto.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Slums package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Slums", token);
        await using var owner = inputs;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_ghetto",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        Assert.Equal(document.Materials.Count, preview.Materials.Count);
        Assert.False(P8Ps3ParkSceneAdapter.RequiresOpaqueCapture(preview));
        var expected = new Dictionary<string, (byte Reference, uint Texture)>(StringComparer.Ordinal)
        {
            ["mat_03B9CE6F"] = (190, 0x7F826052),
            ["mat_180EBC25"] = (50, 0xEBD9022A),
            ["mat_2531FD0B"] = (200, 0xBFC0CF89),
            ["mat_2C87B120"] = (200, 0x82A0E639),
            ["mat_32048278"] = (190, 0x7F826052),
            ["mat_407CD7F7"] = (50, 0xD0C008BE),
            ["mat_67D50B6B"] = (50, 0x8D0E0B06),
            ["mat_77D0D7C5"] = (99, 0x0483A769),
            ["mat_8973CB83"] = (50, 0xD0C008BE),
            ["mat_89DB6A47"] = (5, 0x8D0E0B06),
            ["mat_8B96875C"] = (50, 0xEBD9022A),
            ["mat_8D7026A6"] = (120, 0x651078B1),
            ["mat_8EB6AE5E"] = (99, 0x664212D0),
            ["mat_A2F63984"] = (90, 0xB2875EAF),
            ["mat_CB87FC4A"] = (180, 0xEC9980D2),
            ["mat_F3C15A1B"] = (29, 0xB209228B),
            ["mat_F4BD8A3B"] = (55, 0x39D23E70),
            ["mat_F79874FA"] = (99, 0xC9321EAA)
        };
        var indices = Enumerable.Range(0, document.Materials.Count)
            .ToDictionary(index => document.Materials[index].Name, StringComparer.Ordinal);
        var draws = preview.Meshes.SelectMany(mesh => mesh.Primitives)
            .ToLookup(primitive => primitive.MaterialIndex);
        foreach (var (name, index) in indices)
        {
            var portable = document.Materials[index];
            var native = preview.Materials[index];
            if (!expected.TryGetValue(name, out var sourceAlpha))
            {
                if (draws[index].Any() &&
                    portable.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { Decal: { } decal }])
                {
                    Assert.Equal(ModelAlphaMode.Blend, portable.AlphaMode);
                    Assert.Equal(SceneAlphaMode.Blend, native.AlphaMode);
                    Assert.Equal(decal.Reference / 255f, native.BlendAlphaCutoff);
                }
                else
                {
                    Assert.Equal(ModelAlphaMode.Opaque, portable.AlphaMode);
                    Assert.Equal(SceneAlphaMode.Opaque, native.AlphaMode);
                }
                continue;
            }

            var cutoff = sourceAlpha.Reference / 255f;
            Assert.Equal(ModelAlphaMode.Mask, portable.AlphaMode);
            Assert.Equal(cutoff, portable.AlphaCutoff);
            Assert.Equal(SceneAlphaMode.Mask, native.AlphaMode);
            Assert.Equal(cutoff, native.AlphaCutoff);
            Assert.Equal(SceneMaskEdge.Exact, native.MaskEdge);
            var binding = Assert.IsType<SceneTextureBinding>(native.Texture);
            Assert.Equal(portable.TextureIndex, binding.ImageIndex);
            Assert.Equal(sourceAlpha.Texture, document.Textures[binding.ImageIndex].NativeChecksum);
            Assert.NotEmpty(draws[index]);
        }

        Assert.Equal(44, expected.Keys.Sum(name => draws[indices[name]].Count()));
        Assert.Equal(2, draws[indices["mat_2531FD0B"]].Count());
        Assert.Single(draws[indices["mat_8D7026A6"]]);
        var mixed = indices["mat_77D0D7C5"];
        var portableDraws = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .Where(primitive => primitive.Indices.Length > 0).ToLookup(primitive => primitive.MaterialIndex);
        Assert.Equal(3, portableDraws[mixed].Count());
        Assert.Equal(3, draws[mixed].Count());
        Assert.All(portableDraws[mixed].SelectMany(draw => draw.Vertices), vertex => Assert.Equal(1f, vertex.Color.W));
        Assert.All(draws[mixed].SelectMany(draw => draw.Vertices), vertex => Assert.Equal(1f, vertex.Color.W));

        var position = new Vector3(BitConverter.UInt32BitsToSingle(0x436D7E95),
            BitConverter.UInt32BitsToSingle(0x40D78DC6), BitConverter.UInt32BitsToSingle(0xC3484007));
        var topDownUv = new Vector2((float)BitConverter.UInt16BitsToHalf(0x128A),
            1f - (float)BitConverter.UInt16BitsToHalf(0x3BFF));
        // Slums draw 1449 has a source alpha of zero at vertex 28. The shader never reads it.
        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene.Sectors
            .SelectMany(sector => sector.Meshes).ElementAt(1449).Vertices[28];
        Assert.Equal(position, original.Position);
        Assert.Equal(new Vector4(1f, 1f, 1f, 0f), original.Color);
        var projected = draws[mixed].SelectMany(draw => draw.Indices.Select(index => draw.Vertices[index]))
            .Where(vertex => vertex.Position == position && vertex.TexCoord == topDownUv).ToArray();
        Assert.Equal(2, projected.Length);
        Assert.All(projected, vertex => Assert.Equal(Vector4.One, vertex.Color));
    }

    [CorpusFact]
    public async Task NamedSkateShopRetainsTheOriginalGeometryAndDiffuseBindings()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_skateshop.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Skate Shop package is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(install, "Z_Skateshop", token);
        await using var owner = inputs;
        Assert.Equal(0x687DD86Fu, Assert.IsType<ArchiveAssetSource>(source).Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_skateshop",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.Equal(929, native.Scene.Sectors.Sum(sector => sector.Meshes.Length));
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        Assert.True(P8Ps3ParkSceneAdapter.RequiresOpaqueCapture(preview));
        Assert.Equal(42, preview.Images.Count);

        var mask = native.P8Ps3ParkTextures!.MipChains[0xDC1D1D9E].Decode(token);
        Assert.Equal([64, 32, 16, 8, 4], mask.Select(level => level.Width));
        Assert.Equal([64, 32, 16, 8, 4], mask.Select(level => level.Height));
        using var firstLower = Image.Load<Rgba32>(mask[0].CopyContent());
        var minRed = byte.MaxValue;
        firstLower.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                foreach (var pixel in accessor.GetRowSpan(y))
                {
                    minRed = Math.Min(minRed, pixel.R);
                }
            }
        });
        Assert.Equal((byte)16, minRed);

        var diffuseIndex = Assert.Single(document.Textures.Select((texture, index) => (texture, index))
            .Where(item => item.texture.NativeChecksum == 0xDE1246D4)).index;
        Assert.Equal([32, 16, 8, 4], preview.Images[diffuseIndex].MipLevels.Select(level => level.Width));
        Assert.Equal(document.TriangleCount, preview.Meshes.Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Count / 3)));

        var cones = CheckLight(0xF9067CA7, 0xE893F0D3, 11, 0, 0x3F6, doubleSided: true);
        var lamps = CheckLight(0xB6541A1D, 0x636679FA, 5, 50, 0x300, doubleSided: false);
        Assert.All(preview.Materials.Where((_, index) => index != cones.Index && index != lamps.Index), material =>
        {
            Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
            Assert.Null(material.RenderState);
        });

        Assert.Equal(Vector4.One, document.Materials[lamps.Index].BaseColor);
        var lampDraws = native.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .Select((draw, ordinal) => (Draw: draw, Ordinal: ordinal))
            .Where(item => item.Draw.MaterialChecksum == 0xB6541A1D).ToArray();
        Assert.Equal([137, 140, 143, 235, 430], lampDraws.Select(item => item.Ordinal));
        Assert.All(lampDraws.SelectMany(item => item.Draw.Vertices), vertex => Assert.Equal(1f, vertex.Color.W));
        using var lamp = Image.Load<Rgba32>(document.Textures[lamps.Image].PngBytes!);
        Assert.Equal((128, 128), (lamp.Width, lamp.Height));
        Assert.Equal(new Rgba32(0, 0, 0, 255), lamp[0, 0]);
        Assert.InRange(lamp[64, 64].R, 240, 255);
        lamp.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                foreach (var pixel in accessor.GetRowSpan(y))
                {
                    Assert.Equal(255, pixel.A);
                }
            }
        });

        using var packageBytes = new MemoryStream();
        BlendPackageWriter.Write(document, packageBytes, "z_skateshop.blend", token);
        packageBytes.Position = 0;
        using var blendPackage = new ZipArchive(packageBytes, ZipArchiveMode.Read);
        using var manifestStream = blendPackage.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var blendMaterials = manifest.RootElement.GetProperty("Materials");
        foreach (var (lightIndex, alphaReference, order) in new[] { (cones.Index, 0, 246f), (lamps.Index, 50, 0f) })
        {
            var coverage = blendMaterials[lightIndex].GetProperty("NativeMetadata")[0];
            Assert.Equal("source_alpha_additive", coverage.GetProperty("inspectionBlend").GetString());
            Assert.Equal("greater", coverage.GetProperty("alphaComparison").GetString());
            Assert.Equal(alphaReference, coverage.GetProperty("alphaReference").GetInt32());
            Assert.Equal(0x00010302, coverage.GetProperty("rsxSourceBlendFactors").GetInt32());
            Assert.Equal(1, coverage.GetProperty("rsxDestinationBlendFactors").GetInt32());
            Assert.Equal(0x80068006u, coverage.GetProperty("rsxBlendEquations").GetUInt32());
            Assert.True(coverage.GetProperty("depthTest").GetBoolean());
            Assert.True(coverage.GetProperty("depthWrite").GetBoolean());
            Assert.Equal("less_equal", coverage.GetProperty("depthComparison").GetString());
            Assert.Equal(order, coverage.GetProperty("authoredSortOrder").GetSingle());
        }

        (int Index, int Image) CheckLight(uint materialChecksum, uint textureChecksum, int drawCount,
            byte rawReference, int priority, bool doubleSided)
        {
            var index = document.Materials.FindIndex(material =>
                material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata sourceMaterial] &&
                sourceMaterial.Checksum == materialChecksum);
            Assert.True(index >= 0);
            var original = document.Materials[index];
            var sourceState = Assert.IsType<P8Ps3ParkMaterialRenderMetadata>(Assert.Single(original.NativeMetadata));
            Assert.Equal(1u, sourceState.Shader!.RenderState[4]);
            Assert.Equal(doubleSided ? 8u : 0u, sourceState.Shader.RenderState[1]);
            Assert.Equal(0, sourceState.Source.DiffuseUvSet);
            Assert.Equal(1f, sourceState.Source.DiffuseUvScale);
            Assert.Equal("m_sampPass0Diffuse", Assert.Single(sourceState.Source.SamplerRoles));
            var light = preview.Materials[index];
            Assert.Equal(SceneAlphaMode.Additive, light.AlphaMode);
            Assert.True(light.Unlit);
            Assert.Equal(doubleSided, light.DoubleSided);
            Assert.Equal(original.BaseColor, light.BaseColor);
            var binding = Assert.IsType<SceneTextureBinding>(light.Texture);
            Assert.Equal(original.TextureIndex, binding.ImageIndex);
            Assert.Equal(textureChecksum, document.Textures[binding.ImageIndex].NativeChecksum);
            var cutoff = rawReference / 255f;
            Assert.Equal(cutoff, light.BlendAlphaCutoff);
            var state = Assert.IsType<SceneRenderState>(light.RenderState);
            var blend = Assert.IsType<SceneBlendState>(state.Blend);
            Assert.True(blend.Enabled);
            Assert.Equal(new Vector4(0.5f, 0.25f, 0.5f, 0.5f),
                blend.Evaluate(new Vector4(0.5f, 0f, 0.5f, 0.5f), new Vector4(0.25f, 0.25f, 0.25f, 0.75f)));
            var alphaTest = Assert.IsType<SceneAlphaTest>(state.AlphaTest);
            Assert.True(alphaTest.Enabled);
            Assert.Equal(SceneCompareFunction.Greater, alphaTest.Compare);
            Assert.Equal((ulong?)rawReference, alphaTest.RawReference);
            Assert.Equal((double)cutoff, alphaTest.Reference);
            Assert.False(alphaTest.Evaluate(cutoff));
            Assert.True(alphaTest.Evaluate(1f));
            var depth = Assert.IsType<SceneDepthState>(state.Depth);
            Assert.True(depth.Test);
            Assert.True(depth.Write);
            Assert.Equal(SceneCompareFunction.LessEqual, depth.Compare);
            Assert.Equal(0d, depth.ConstantBias);
            Assert.Equal(0d, depth.SlopeBias);
            var order = Assert.IsType<SceneDrawOrder>(state.DrawOrder);
            Assert.Equal(priority, order.Priority);
            Assert.Equal(SceneDrawSort.BackToFront, order.Sort);
            Assert.Equal(drawCount, preview.Meshes.SelectMany(mesh => mesh.Primitives)
                .Count(primitive => primitive.MaterialIndex == index));
            return (index, binding.ImageIndex);
        }
    }
}
