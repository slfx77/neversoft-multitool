// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcWiiSeparateAlphaTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("z_med02", 0xC6C2A158u, 0xDD83B313u, "green", 112, 19, 127, 77, 81, 45, 152)]
    [InlineData("z_mp08", 0x2EE4AE38u, 0xEA10F27Fu, "blue", 0, 115, 54, 132, 123, 126, 178)]
    public void RetailOnePassCoverageReachesTheModelAndTheGlb(string zone, uint materialKey, uint textureKey,
        string channel, int reference, int x, int y, byte red, byte green, byte blue, byte alpha)
    {
        const string build = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
        var root = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "worlds", "worldZones");
        Assert.SkipUnless(Directory.Exists(root), "The original Downhill Jam Wii build is unavailable.");
        var folder = Directory.EnumerateDirectories(root)
            .Single(path => Path.GetFileName(path).Equals(zone, StringComparison.OrdinalIgnoreCase));
        using var archive = ArchiveFileSystem.TryOpen(Path.Combine(folder, zone + ".pak.ngc"));
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var entry = Assert.Single(backend.Entries, item => item.PakTypeHash == 0x7EA7357Bu);
        var source = new ArchiveAssetSource(backend, entry);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });
        var material = Assert.Single(document.Materials, item => item.NativeMetadata.OfType<XbxMaterialRenderMetadata>()
            .Any(original => original.Checksum == materialKey));
        var binding = Assert.Single(material.NativeMetadata.OfType<NgcWiiCoverageRenderMetadata>());
        Assert.Equal(channel, binding.ToDictionary()["channel"]);
        Assert.Equal(reference, binding.Source.Cutoff);
        var blend = channel == "green";
        Assert.Equal(blend ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque, material.AlphaMode);
        var texture = document.Textures[Assert.IsType<int>(material.TextureIndex)];
        Assert.Equal(textureKey, texture.NativeChecksum);
        using var image = Image.Load<Rgba32>(Assert.IsType<byte[]>(texture.PngBytes));
        Assert.Equal(new Rgba32(red, green, blue, alpha), image[x, y]);

        var index = document.Materials.IndexOf(material);
        var vertices = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .Where(primitive => primitive.MaterialIndex == index).SelectMany(primitive => primitive.Vertices).ToArray();
        Assert.NotEmpty(vertices);
        Assert.All(vertices, vertex => Assert.Equal(1f, vertex.Color.W));

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        using var stream = new MemoryStream(Assert.IsType<byte[]>(glb), writable: false);
        var rootModel = ModelRoot.ReadGLB(stream);
        var exported = Assert.Single(rootModel.LogicalMaterials, item => item.Name == material.Name);
        Assert.Equal(blend ? AlphaMode.BLEND : AlphaMode.OPAQUE, exported.Alpha);
        Assert.Equal(reference, exported.Extras!["neversoftWiiGxCoverage"]!["alphaReference"]!.GetValue<int>());

        if (zone == "z_med02")
        {
            VerifyAuthoredLevels(document, rootModel, exported, binding);
            var altered = source.ReadBytes();
            var padding = altered.AsSpan(0x6240 + 80, 5);
            Assert.False(padding.ContainsAnyExcept((byte)0));
            // A later unit-1 MODE0 write would replace the matched alpha sampler.
            byte[] differentMode = [0x61, 0x81, 0, 0, 0];
            differentMode.CopyTo(padding);
            _ = NgcSceneFile.ParseForExport(altered, out _, out var alteredCoverage);
            Assert.False(alteredCoverage?.Coverage.ContainsKey(index) ?? false);
        }
        else
        {
            Assert.Single(binding.MipLevels);
            Assert.Null(exported.Extras![WiiGxCoverageMipExport.MaterialKey]);
        }
    }

    private static void VerifyAuthoredLevels(ModelDocument document, ModelRoot model,
        Material material, NgcWiiCoverageRenderMetadata binding)
    {
        Assert.Equal(5, binding.MipLevels.Count);
        var textureIndex = material.Extras![WiiGxCoverageMipExport.MaterialKey]!.GetValue<int>();
        var library = model.DefaultScene.Extras![WiiGxCoverageMipExport.LibraryKey]!;
        var chain = Assert.Single(library["chains"]!.AsArray(), entry => entry!["id"]!.GetValue<int>() == textureIndex)!;
        var levels = chain["levels"]!.AsArray();
        Assert.Equal(5, levels.Count);
        var last = levels[4]!;
        Assert.Equal(8, last["width"]!.GetValue<int>());
        Assert.Equal(8, last["height"]!.GetValue<int>());
        using var image = Image.Load<Rgba32>(Convert.FromBase64String(last["png"]!.GetValue<string>()));
        // A freshly downsampled version of mip zero rounds this texel's green-derived alpha to 25.
        var authored = new Rgba32(97, 105, 66, 26);
        Assert.Equal(authored, image[6, 7]);

        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "wii-coverage.blend");
        payload.Position = 0;
        using var package = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(package.GetEntry("manifest.json")!.Open());
        var texture = manifest.RootElement.GetProperty("Textures")[textureIndex];
        var packedLevels = texture.GetProperty("NativeWiiCoverageMipLevels");
        Assert.Equal(5, packedLevels.GetArrayLength());
        Assert.Equal(texture.GetProperty("RgbaPath").GetString(), packedLevels[0].GetProperty("RgbaPath").GetString());
        using var bytes = new BinaryReader(package.GetEntry(packedLevels[4].GetProperty("RgbaPath").GetString()!)!.Open());
        Assert.Equal(248, bytes.ReadBytes((7 * 8 + 6) * 4).Length);
        Assert.Equal(new byte[] { 97, 105, 66, 26 }, bytes.ReadBytes(4));
    }
}
