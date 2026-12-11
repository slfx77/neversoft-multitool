// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Rendering;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcWiiIndirectTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailEdinburghPreservesItsNormalBasisAndBothOriginalMipLadders()
    {
        const string build = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build));
        var folder = Path.Combine(install, "worlds", "worldZones", "z_edn09");
        var world = Path.Combine(folder, "z_edn09.pak.ngc");
        var network = Path.Combine(folder, "z_edn09_net.pak.ngc");
        Assert.SkipUnless(File.Exists(world) && File.Exists(network), "The original Edinburgh archives are unavailable.");

        var token = TestContext.Current.CancellationToken;
        var head = DhjWiiZoneSection.Open(install, "Z_EDN", token);
        var light = DhjWiiCourseLighting.Read(head, token);
        Assert.NotNull(light);
        var metadata = new DhjWiiStartupLightMetadata("Z_EDN", light);
        CheckArchive(world, 6, 1, 15, metadata);
        CheckArchive(network, 5, 0, 16, metadata);
    }

    private static void CheckArchive(string path, int baseLevels, int scale, int matrixScale, DhjWiiStartupLightMetadata light)
    {
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var geometry = Assert.Single(backend.Entries, entry => entry.PakTypeHash == 0x7EA7357Bu);
        var source = new ArchiveAssetSource(backend, geometry);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });

        var state = Assert.Single(document.Materials.SelectMany(material => material.NativeMetadata).OfType<NgcWiiIndirectInputsMetadata>());
        Assert.Equal(scale, state.Source.IndirectScaleS);
        Assert.Equal(scale, state.Source.IndirectScaleT);
        Assert.Equal(matrixScale, state.Source.MatrixScale);
        Assert.Equal(0xE5E945D9u, document.Textures[state.Base.TextureIndex].NativeChecksum);
        Assert.Equal(0x7577B173u, document.Textures[state.Auxiliary.TextureIndex].NativeChecksum);
        Assert.Equal(baseLevels, state.Base.MipLevels.Count);
        Assert.Equal(5, state.Auxiliary.MipLevels.Count);
        Assert.Equal(new byte[] { 127, 127, 127, 128 }, state.Auxiliary.MipLevels[^1].Rgba.AsSpan((6 * 8 + 3) * 4, 4).ToArray());

        var primitive = Assert.Single(document.Meshes.SelectMany(mesh => mesh.Primitives), item => item.WiiGxBasis is not null);
        var corners = primitive.WiiGxBasis!.Corners;
        Assert.Equal(primitive.Vertices.Length, corners.Length);
        Assert.All(corners, corner => Assert.NotEqual(corner.Tangent, corner.Binormal));
        document.NativeMetadata.Add(light);
        CheckGlb(document, state, corners.Length);
        CheckBlender(document, state, corners.Length);
    }

    private static void CheckGlb(ModelDocument document, NgcWiiIndirectInputsMetadata state, int cornerCount)
    {
        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        using var input = new MemoryStream(Assert.IsType<byte[]>(bytes), writable: false);
        var glb = ModelRoot.ReadGLB(input);
        var primitive = Assert.Single(glb.LogicalMeshes.SelectMany(mesh => mesh.Primitives),
            item => item.Material?.Extras?[WiiGxIndirectExport.MaterialKey] is not null);
        Assert.Equal(AlphaMode.OPAQUE, primitive.Material!.Alpha);
        foreach (var name in new[] { WiiGxBasisGeometry.NormalName, WiiGxBasisGeometry.TangentName, WiiGxBasisGeometry.BinormalName })
        {
            var layer = primitive.GetVertexAccessor(name);
            Assert.NotNull(layer);
            Assert.Equal(DimensionType.VEC3, layer.Dimensions);
            Assert.InRange(layer.Count, 3, cornerCount);
        }
        var metadata = primitive.Material.Extras![WiiGxIndirectExport.MaterialKey]!;
        var auxiliary = metadata["auxiliary"]!;
        Assert.True(metadata["runtimeLightingRequired"]!.GetValue<bool>());
        Assert.Equal(0x0020D5u, auxiliary["mode0"]!.GetValue<uint>());
        var texture = glb.LogicalTextures[auxiliary["texture"]!.GetValue<int>()];
        Assert.True(texture.PrimaryImage.Content.Content.Span.SequenceEqual(state.Auxiliary.MipLevels[0].GetPngBytes()));

        var scene = GlbModelLoader.Load(glb, null, 0);
        Assert.NotNull(scene.WiiIndirectLighting);
        var draw = Assert.Single(scene.Submeshes, mesh => mesh.WiiIndirect is not null);
        Assert.Equal(draw.VertexCount, draw.WiiIndirect!.Corners.Length);
    }

    private static void CheckBlender(ModelDocument document, NgcWiiIndirectInputsMetadata state, int cornerCount)
    {
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "retail-indirect.blend");
        payload.Position = 0;
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var primitive = Assert.Single(manifest.RootElement.GetProperty("Meshes").EnumerateArray()
            .SelectMany(mesh => mesh.GetProperty("Primitives").EnumerateArray()),
            item => item.TryGetProperty("WiiGxNormalBasisBuffer", out var path) && path.ValueKind == JsonValueKind.String);
        var buffer = primitive.GetProperty("WiiGxNormalBasisBuffer").GetString();
        Assert.Equal(cornerCount * 9 * sizeof(float), zip.GetEntry(buffer!)!.Length);
        var texture = manifest.RootElement.GetProperty("Textures")[state.Auxiliary.TextureIndex];
        var mips = texture.GetProperty("NativeWiiCoverageMipLevels");
        Assert.Equal(5, mips.GetArrayLength());
        Assert.Equal(8 * 8 * 4, zip.GetEntry(mips[4].GetProperty("RgbaPath").GetString()!)!.Length);
        var light = Assert.Single(manifest.RootElement.GetProperty("NativeMetadata").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "wii_gx_startup_light");
        Assert.Equal(0x61FAF730u, light.GetProperty("stateChecksum").GetUInt32());
    }
}
