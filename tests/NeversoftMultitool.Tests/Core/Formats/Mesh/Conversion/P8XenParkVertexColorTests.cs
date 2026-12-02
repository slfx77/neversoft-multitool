// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8XenParkVertexColorTests(TestPaths paths)
{
    [Fact]
    public void OnlyVerifiedDefaultPassRetainsItsUnclampedMultiplier()
    {
        var value = new Vector4(1.5f, 0.25f, -0.125f, 0.75f);
        var original = new NextGenXenMaterialInfo(0xA61354DB, [0xF8D3475F], [], [value], [1], null);
        Assert.True(P8XenParkVertexColorInputs.TryRead(original, out var texture, out var color));
        Assert.Equal(0xF8D3475Fu, texture);
        Assert.Equal(value, color);
        Assert.False(P8XenParkVertexColorInputs.TryRead(original with { ShaderChecksum = 0 }, out _, out _));
        Assert.False(P8XenParkVertexColorInputs.TryRead(original with { RenderState = [2] }, out _, out _));
        Assert.False(P8XenParkVertexColorInputs.TryRead(original with { PixelProperties = [] }, out _, out _));
        Assert.False(P8XenParkVertexColorInputs.TryRead(original with { PixelProperties = [new(float.NaN)] }, out _, out _));
    }

    [CorpusFact]
    public void TrainingRetainsOriginalTextureWhenTheDrawHasNoUv0()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)");
        Assert.SkipWhen(P8XenParkSource.FindPackage(install) is null, "Retail Project 8 Xbox 360 is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var park = Assert.Single(P8XenParkSource.FindCatalog(install, token), park => park.Zone == "z_training");
        using var file = ArchiveFileSystem.TryOpen(park.Package);
        Assert.NotNull(file);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(file);
        Assert.NotNull(backend);
        var main = P8XenParkSource.FindMain(backend, token);
        Assert.NotNull(main);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main, FileName = main.EntryName, OutputStem = park.Zone,
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
        });
        var inputs = Assert.Single(document.Materials.Select(material => material.P8XenVertexColor),
            value => value?.MaterialChecksum == 0x29D52799);
        Assert.NotNull(inputs);
        Assert.False(inputs.HasAuthoredUv0);
        Assert.Equal(0x281566A3u, inputs.TextureChecksum);
        Assert.NotEmpty(inputs.Image.Pixels!);
    }

    [CorpusFact]
    public void OriginalParkExportsEditableInputsFromItsOwnBankAndKeepsTheActiveSurface()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)");
        var packagePath = P8XenParkSource.FindPackage(install);
        Assert.SkipWhen(packagePath is null, "Retail Project 8 Xbox 360 Skate Park package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var file = ArchiveFileSystem.TryOpen(packagePath);
        Assert.NotNull(file);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(file);
        Assert.NotNull(backend);
        var source = P8XenParkSource.FindMain(backend, token);
        Assert.NotNull(source);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = P8XenParkSource.Zone,
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
        });
        Assert.Empty(document.Textures);
        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene.Materials;
        var index = Array.FindIndex(original, m => m.Checksum == 0x89B10679);
        Assert.InRange(index, 0, document.Materials.Count - 1);
        Assert.Null(document.Materials[index].TextureIndex);
        Assert.Equal(ModelAlphaMode.Opaque, document.Materials[index].AlphaMode);
        Assert.Equal(Vector4.One, document.Materials[index].BaseColor);

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "Skate Park.blend");
        package.Position = 0;
        using var zip = new ZipArchive(package, ZipArchiveMode.Read);
        using var json = zip.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(json);
        var materials = manifest.RootElement.GetProperty("Materials");
        var layers = materials.EnumerateArray().Where(m => m.TryGetProperty("P8XenVertexColor", out _))
            .Select(m => m.GetProperty("P8XenVertexColor")).ToArray();
        Assert.Equal(13, layers.Length);
        Assert.Equal(layers.Select(l => l.GetProperty("PngPath").GetString()).Distinct().Count(),
            zip.Entries.Count(e => e.FullName.StartsWith("native-p8-xen/", StringComparison.Ordinal)));
        var layer = materials[index].GetProperty("P8XenVertexColor");
        Assert.Equal("89B10679", layer.GetProperty("MaterialChecksum").GetString());
        Assert.Equal("F8D3475F", layer.GetProperty("TextureChecksum").GetString());
        Assert.True(layer.GetProperty("HasAuthoredUv0").GetBoolean());
        const string expectedFetch = "8200000200000052001FE0FF00000D10000001C000000A00";
        var inputs = Assert.IsType<P8XenParkVertexColorInputs>(document.Materials[index].P8XenVertexColor);
        Assert.Equal(expectedFetch, Convert.ToHexString(inputs.TextureFetch.Span));
        Assert.Equal(expectedFetch, layer.GetProperty("TextureFetch").GetString());
        var color = Assert.Single(original[index].NextGenXen!.PixelProperties);
        Assert.Equal(new[] { color.X, color.Y, color.Z, color.W },
            layer.GetProperty("Pass0Color").EnumerateArray().Select(c => c.GetSingle()).ToArray());
        var bank = Assert.Single(backend.Entries, e => e.PakFullNameChecksum == 0x938D4534);
        var image = Assert.Single(NextGenTexFile.ReadXenonSelection(file.ReadEntry(bank), new HashSet<uint> { 0xF8D3475F }, token));
        using var png = zip.GetEntry(layer.GetProperty("PngPath").GetString()!)!.Open();
        using var buffer = new MemoryStream();
        png.CopyTo(buffer);
        buffer.Position = 0;
        var decoded = ImageFrameDecoder.DecodeFirstFrame(buffer, "PNG", validateCompleteImage: true, skipMetadata: false);
        Assert.Equal((image.Width, image.Height), (decoded.Width, decoded.Height));
        Assert.Equal(image.Pixels, decoded.Pixels.ToArray());
    }
}
