// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SceneTextureBinding = Slfx77.Multitool.Core.Models.SceneTextureBinding;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ProvingGroundXenParkIntegrationTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailBellPreparesItsBillboardsAndOwnedCollision()
    {
        const string build = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var package = Path.Combine(install, "DATA", "COMPRESSED", "ZONES", "z_bell.pak.xen");
        Assert.SkipWhen(!File.Exists(package), "The retail Xbox 360 Bell is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var listing = Assert.Single(ProvingGroundXenParkSource.FindCatalog(package, token));
        Assert.Equal("Bell", listing.Name);
        Assert.Equal(ProvingGroundXenParkSource.BellZone, listing.Zone);

        var (source, _, inputs, _) = NamedParkRenderInput.Open(install, "Bell", token);
        await using var owner = inputs;
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Equal(0xF0AD910Fu, main.Entry.PakFullNameChecksum);
        var collision = Assert.Single(main.Backend.Entries, entry => entry.PakFullNameChecksum == 0x56B62B2B);
        Assert.Equal(main.Entry.PakFullNameChecksum, collision.PakParentChecksum);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            OutputStem = listing.Zone,
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = true,
            CancellationToken = token
        });
        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(original.IsProvingGroundXenBell);
        Assert.Equal(364, original.Scene.Sectors.Length);
        var draws = original.Scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
        Assert.Equal(779, draws.Length);
        var order = draws.Select(static draw => Assert.IsType<ProvingGroundXenTerrainDraw>(draw.ProvingGroundXenTerrainDraw)).ToArray();
        Assert.Equal(Enumerable.Range(0, 779), order.Select(static draw => draw.PhysicalIndex));
        Assert.Equal(Enumerable.Range(0, 779), order.Select(static draw => draw.TraversalIndex).Order());
        Assert.Equal(0, order[319].TraversalIndex);
        Assert.Equal(778, order[70].TraversalIndex);
        Assert.Equal(610, order.Count(static draw => draw.DistanceMode == 0 && draw.OrderGroup == 2));
        Assert.Equal(167, order.Count(static draw => draw.DistanceMode == 3 && draw.OrderGroup == 2));
        Assert.Equal(2, order.Count(static draw => draw.DistanceMode == 3 && draw.OrderGroup == 3));
        Assert.Equal(0x20042u, order[732].SourceFlags);
        Assert.Equal((byte)0, order[732].MeshMode);
        Assert.Equal(50f, BitConverter.UInt32BitsToSingle(order[432].OrderBits));
        Assert.Equal(0f, order[674].SourceRadius);
        var billboards = draws.Where(static draw => draw.MaterialChecksum == ProvingGroundBellBillboardDraw.Material).ToArray();
        Assert.Equal(10, billboards.Length);
        Assert.Equal(new[] { 714, 311, 525, 465, 373, 740, 351, 429, 229, 658 },
            billboards.Select(static draw => draw.ProvingGroundXenTerrainDraw!.Value.TraversalIndex));
        Assert.Equal(10, billboards.Select(static draw => draw.ProvingGroundBillboardPivot).Distinct().Count());
        Assert.All(billboards, static draw =>
        {
            Assert.Equal<Vector3?>(draw.BsphereCenter, draw.ProvingGroundBillboardPivot);
            Assert.Equal(4, Assert.Single(draw.ExtraTexCoords).Length);
            Assert.All(draw.Vertices, static vertex => Assert.True(vertex.HasNormal));
        });
        var baseMask = original.TextureProvider?.Invoke(ProvingGroundBellBillboardDraw.MaskTexture);
        Assert.NotNull(baseMask);
        var billboardSource = Assert.Single(original.Scene.Materials,
            material => material.Checksum == ProvingGroundBellBillboardDraw.Material);
        var maskLevels = billboardSource.XenMaskLowerMips;
        Assert.NotNull(maskLevels);
        Assert.Equal(new[] { 16, 8, 4, 2 }, maskLevels.Select(mip => mip.Width));
        foreach (var mask in maskLevels.Select(mip => mip.CopyContent()).Prepend(baseMask))
        {
            using var pixels = Image.Load<Rgba32>(mask);
            for (var y = 0; y < pixels.Height; y++)
            for (var x = 0; x < pixels.Width; x++)
                Assert.Equal(new Rgba32(255, 255, 255, 255), pixels[x, y]);
        }
        var overlay = Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(collision.Name, overlay.CompanionName);
        Assert.Equal(788, overlay.ObjectCount);
        Assert.Equal(36584, overlay.TriangleCount);

        Assert.True(ProvingGroundXenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        var posed = native.Nodes.Where(static node => node.Billboard is not null).ToArray();
        Assert.Equal(10, posed.Length);
        var billboardIndices = new HashSet<int>();
        var billboardPrimitive = Assert.Single(native.Meshes[posed[0].MeshIndex!.Value].Primitives);
        var diffuse = Assert.IsType<SceneTextureBinding>(native.Materials[billboardPrimitive.MaterialIndex!.Value].Texture);
        Assert.Equal(ProvingGroundBellBillboardDraw.DiffuseTexture, document.Textures[diffuse.ImageIndex].NativeChecksum);
        var sampler = native.Samplers[diffuse.SamplerIndex];
        Assert.Equal(4, sampler.Anisotropy?.Maximum);
        Assert.Equal(Slfx77.Multitool.Core.Models.SceneTextureFilter.LinearMipmapLinear, sampler.MinFilter);
        var levels = native.Images[diffuse.ImageIndex].MipLevels;
        Assert.Equal(new[] { 64, 32, 16, 8, 4, 2 }, levels.Select(mip => mip.Width));
        using var smallest = Image.Load<Rgba32>(levels[^1].CopyContent());
        Assert.Equal(new Rgba32(162, 166, 151, 158), smallest[0, 0]);
        Assert.Equal(new Rgba32(167, 170, 153, 166), smallest[1, 1]);
        foreach (var node in posed)
        {
            var primitive = Assert.Single(native.Meshes[node.MeshIndex!.Value].Primitives);
            var maskUvs = Assert.Single(primitive.AdditionalTextureCoordinates).Values;
            Assert.Equal(primitive.Vertices.Count, maskUvs.Count);
            Assert.Equal(4, maskUvs.Distinct().Count());
            using var extras = JsonDocument.Parse(Assert.IsType<string>(primitive.ExtrasJson));
            var drawExtras = extras.RootElement.GetProperty(ProvingGroundXenTerrainDraw.ExtrasKey);
            var physical = drawExtras.GetProperty("physicalIndex").GetInt32();
            Assert.True(billboardIndices.Add(physical));
            Assert.Equal(ProvingGroundBellBillboardDraw.Material, draws[physical].MaterialChecksum);
            Assert.Equal(order[physical].TraversalIndex, drawExtras.GetProperty("traversalIndex").GetInt32());
            Assert.Equal(order[physical].SourceCenter.X, drawExtras.GetProperty("sourceCenter")[0].GetSingle());
        }
        Assert.Contains(native.Materials, static material => material.BaseColor == new Vector4(1.5f, 1.5f, 1.5f, 1f));
    }

    [CorpusFact]
    public async Task RetailBedroomPreparesAllDrawsAndKeepsTheOriginalUndefinedUvValues()
    {
        const string build = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var package = Path.Combine(install, "DATA", "COMPRESSED", "ZONES", "z_bedroom.pak.xen");
        Assert.SkipWhen(!File.Exists(package), "The retail Xbox 360 Bedroom is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = ProvingGroundXenParkSource.FindCatalog(install, token);
        var listed = Assert.Single(catalog, row => row.Zone == "z_bedroom");
        Assert.Equal("Bedroom", listed.Name);
        Assert.Equal(listed, Assert.Single(ProvingGroundXenParkSource.FindCatalog(package, token)));

        var (source, archive, inputs, _) = NamedParkRenderInput.Open(install, "Bedroom", token);
        await using var owner = inputs;
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.NotNull(archive);
        Assert.Same(main, archive.Source);
        Assert.Equal(0xAB0B6E29u, main.Entry.PakFullNameChecksum);
        Assert.Equal(0x0CCA6A7Bu, main.Entry.PakParentChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            OutputStem = listed.Zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var sourceScene = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(sourceScene.IsProvingGroundXenPark);
        Assert.Null(sourceScene.WarehousePlacements);
        Assert.Equal(20, sourceScene.Scene.Sectors.Length);
        Assert.Equal(8, sourceScene.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .Sum(mesh => mesh.Vertices.Count(vertex => float.IsNaN(vertex.TexCoord.X))));
        Assert.All(document.Meshes.SelectMany(mesh => mesh.Primitives).SelectMany(primitive => primitive.Vertices),
            vertex => Assert.True(float.IsFinite(vertex.TexCoord.X) && float.IsFinite(vertex.TexCoord.Y)));
        Assert.True(ProvingGroundXenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(37, native.Images.Count);
        var coverage = document.Materials.SelectMany(material => material.NativeMetadata.OfType<ProvingGroundXenBlendCoverage>())
            .ToArray();
        Assert.Equal(5, coverage.Count(state => state.Mask.HasValue));
        var rug = Assert.Single(coverage, state => state.Checksum == 0x44982A95);
        Assert.Equal((byte)100, rug.Reference);
        Assert.True(rug.DepthWrite);
        var rugMaterial = Assert.Single(document.Materials, material => material.NativeMetadata.Contains(rug));
        Assert.Equal(MathF.BitIncrement(100 * (1f / 255f)), native.Materials[document.Materials.IndexOf(rugMaterial)].BlendAlphaCutoff);
        var draws = native.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(72, draws.Length);
        Assert.Equal(2776, draws.Sum(primitive => primitive.Indices.Count / 3));
    }

    [CorpusFact]
    public async Task RetailInstallListsAndPreparesTheTexturedSkateLounge()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)");
        var compressed = Path.Combine(install, "DATA", "COMPRESSED");
        var original = Path.Combine(compressed, "ZONES", "z_crib.pak.xen");
        Assert.SkipWhen(!File.Exists(original), "The retail Xbox 360 Skate Lounge installation is unavailable.");
        var package = ProvingGroundXenParkSource.FindPackage(install);
        Assert.NotNull(package);
        Assert.Equal(package, ProvingGroundXenParkSource.FindPackage(compressed));
        var token = TestContext.Current.CancellationToken;

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var exit = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = output,
            EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(exit == 0, output.ToString());
        Assert.StartsWith("Your Skate Lounge\tz_crib\t", output.ToString(), StringComparison.Ordinal);

        var (source, archive, inputs, psp) = NamedParkRenderInput.Open(compressed, "Your Skate Lounge", token);
        await using var owner = inputs;
        Assert.Null(psp);
        Assert.NotNull(archive);
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x3F19314Au, main.Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            OutputStem = ProvingGroundXenParkSource.Zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var parsedSource = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        var warehouse = Assert.IsType<ProvingGroundWarehousePlacements>(parsedSource.WarehousePlacements);
        Assert.Equal(43, warehouse.Items.Count);
        (string Name, int Count)[] expected =
        [
            ("Bridge Barrier", 2), ("Camera Stand", 1), ("Girder", 2), ("PB Natas", 3),
            ("QP Barrier", 11), ("Slums Dumpster", 4), ("Small Kicker", 19), ("Water Wood", 1)
        ];
        Assert.Equal(expected, warehouse.Items
            .GroupBy(placement => placement.Prop.Name).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key, group.Count())));
        var first = warehouse.Items[0];
        Assert.Equal(0xE4F0D254u, first.Prop.ModelKey);
        Assert.Equal(0, first.PieceIndex);
        Assert.Equal(@"Props\RK_Small_Kicker\RK_Small_Kicker", first.ModelPath);
        Assert.Equal(new Vector3(393.98764f, -0.078196004f, -512.478f), first.Position);
        Assert.Equal(new Vector3(0, -0.707088f, 0), first.OrientationVector);
        var last = warehouse.Items[^1];
        Assert.Equal(0xF30E2F0Fu, last.Prop.ModelKey);
        Assert.Equal(55, last.PieceIndex);
        Assert.Equal(new Vector3(407.85126f, -0.053196f, -525.06525f), last.Position);
        Assert.Equal(new Vector3(0, 0.709459f, 0), last.OrientationVector);
        Assert.True(BlendPackageManifest.FromDocument(document, "lounge.blend").FrameParkOnOpen);
        Assert.True(ProvingGroundXenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(ProvingGroundXenParkSceneAdapter.SourceFormat, native.SourceFormat);
        Assert.Equal(18, native.Images.Count);
        Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0x000F5221u);
        Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0x34294183u);
        var primitives = native.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(63, primitives.Length);
        Assert.Equal(1315, primitives.Sum(primitive => primitive.Indices.Count / 3));
        Assert.All(primitives, primitive => Assert.NotNull(native.Materials[primitive.MaterialIndex!.Value].Texture));
    }
}
