// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8XenSkinTextureTests(TestPaths paths)
{
    private string Data => Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
        "DATA", "COMPRESSED");

    [Theory]
    [InlineData("MODELS/SKATER_PRO/pro_hawk.skin.xen")]
    [InlineData("PAK/cas_shared.pak/Pro_Hawk.skin.xen")]
    public void RetailLooseAndExtractedFormsUseTheirOwnTextureDictionary(string relative)
    {
        var path = Path.Combine(Data, relative);
        Assert.SkipUnless(File.Exists(path), "Original Project 8 Xbox 360 Tony skin is unavailable.");
        CheckTony(Parse(new FileSystemAssetSource(path)));
    }

    [Fact]
    public void RetailArchiveSkinRetainsDiffuseAfterContainerCloses()
    {
        var path = Path.Combine(Data, "PAK", "cas_shared.pak.xen");
        Assert.SkipUnless(File.Exists(path), "Original Project 8 Xbox 360 skater PAK is unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        ModelDocument document;
        using (backend.FileSystem)
        {
            var entry = Assert.Single(backend.Entries, item => item.Crc == 0x0302BC8B && item.PakTypeHash == 0x64112E85);
            document = Parse(new ArchiveAssetSource(backend, entry));
        }
        CheckTony(document);
    }

    private static ModelDocument Parse(AssetSource source) => new MeshModelParser().Parse(new MeshImportRequest
    {
        SourceKind = ModelSourceKind.XbxScene,
        Source = source,
        FileName = source.EntryName,
        OutputStem = "Tony",
        CancellationToken = TestContext.Current.CancellationToken
    });

    private static void CheckTony(ModelDocument document)
    {
        var original = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        Assert.Equal(XbxNativeSkinProfile.LaterXen, original.NativeSkinProfile);
        Assert.Equal(7828, document.TriangleCount);
        Assert.Equal(13, document.Materials.Count);
        uint[] diffuseImages = [0x318D4B77, 0x6F351C12, 0xB17B5997, 0xC3B1787B, 0xDA81BF15, 0xE101E245];
        Assert.Equal(diffuseImages, document.Textures.Select(image => image.NativeChecksum!.Value).Order().ToArray());
        // Each emitted corner must use its draw’s authored UVs in the portable image origin.
        var draws = original.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        var primitives = document.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(draws.Length, primitives.Length);
        for (var i = 0; i < draws.Length; ++i)
        {
            var draw = draws[i];
            var primitive = primitives[i];
            var material = original.Materials[primitive.MaterialIndex];
            var slot = Assert.IsType<int>(material.NextGenXen?.DiffuseTextureIndex);
            var image = Assert.IsType<int>(document.Materials[primitive.MaterialIndex].TextureIndex);
            Assert.Equal(material.NextGenXen!.TextureChecksums[slot], document.Textures[image].NativeChecksum);
            Assert.Null(material.NextGenPs3);
            var expectedUvs = draw.Vertices.Select(vertex => new Vector2(vertex.TexCoord.X, 1f - vertex.TexCoord.Y)).ToHashSet();
            Assert.All(primitive.Vertices, vertex => Assert.Contains(vertex.TexCoord, expectedUvs));
        }
        Assert.True(P8SkinSceneAdapter.TryAdapt(document, "original Xbox 360 skin", out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.Equal(P8SkinSceneAdapter.XenFormat, scene!.SourceFormat);
        Assert.Equal(6, scene.Images.Count);
    }
}
