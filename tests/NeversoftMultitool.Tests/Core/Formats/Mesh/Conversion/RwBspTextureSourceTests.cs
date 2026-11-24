using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class RwBspTextureSourceTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StandaloneImportRetainsOneDictionaryForCompatibilityAndLateRasterAccess(bool trailingByte)
    {
        byte[] pixels = [10, 20, 30, 64, 5, 6, 7, 0, 9, 8, 7, 64, 0, 0, 0, 128];
        var bytes = RwTxdNativeTests.Dictionary(4, 1, 32, pixels, []);
        if (trailingByte) bytes = [.. bytes, 1];
        var dir = Directory.CreateTempSubdirectory("nmt-bsp-dictionary-");
        try
        {
            var modelPath = Path.Combine(dir.FullName, "level.bsp");
            var texturePath = Path.ChangeExtension(modelPath, ".tex");
            File.WriteAllBytes(modelPath, RwBspFileTests.BuildMinimalWorld());
            File.WriteAllBytes(texturePath, bytes);
            var source = Parse(modelPath);
            File.Delete(texturePath);
            Assert.Null(source.Sky);
            Assert.NotNull(source.TextureProvider?.Invoke("native.png"));
            var original = Assert.IsType<RwPs2TextureDictionary>(source.TextureDictionary);
            Assert.Equal(bytes, original.Encoded.ToArray());
            Assert.Throws<OperationCanceledException>(() => original.Decode(new CancellationToken(true)));
            var result = original.Decode(TestContext.Current.CancellationToken);
            Assert.Same(result.Textures, original.Decode(TestContext.Current.CancellationToken).Textures);
            if (trailingByte)
            {
                Assert.Empty(result.Textures);
                Assert.Contains("Trailing bytes", result.Reason, StringComparison.Ordinal);
            }
            else
            {
                Assert.Null(result.Reason);
                var raster = Assert.Single(result.Textures);
                Assert.Equal(pixels, raster.Pixels.ToArray());
                Assert.Equal(0x12345678u, raster.Tex1Low);
            }
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [CorpusTheory]
    [InlineData("Foun.bsp", null)]
    [InlineData("Tut.bsp", "Sk3Ed_Bch_Sky.bsp")]
    public void RetailWorldsOwnTheirExactLevelAndSkyDictionaries(string levelName, string? skyName)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var suffix = $"/Levels/{Path.GetFileNameWithoutExtension(levelName)}/{levelName}";
        var path = paths.FindSampleFiles(build, levelName).SingleOrDefault(candidate =>
            candidate.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(path is null, "The retail THPS3 PS2 BSP is unavailable.");
        var source = Parse(path);
        AssertDictionary(source, Path.ChangeExtension(path, ".tex"));
        if (skyName is null)
        {
            Assert.Null(source.Sky);
            AssertFoundryMips(source.TextureDictionary!);
            return;
        }

        Assert.NotNull(source.Sky);
        Assert.True(Thps3Ps2LevelManifest.TryResolve(path, out var resolved));
        Assert.NotNull(resolved);
        Assert.NotNull(resolved.SkyBspPath);
        Assert.Equal(skyName, Path.GetFileName(resolved.SkyBspPath), ignoreCase: true);
        AssertDictionary(source.Sky, Path.ChangeExtension(resolved.SkyBspPath, ".tex"));
        Assert.NotSame(source.TextureDictionary, source.Sky.TextureDictionary);
    }

    private static void AssertFoundryMips(RwPs2TextureDictionary dictionary)
    {
        var (textures, reason) = dictionary.Decode(TestContext.Current.CancellationToken);
        Assert.Null(reason);
        Assert.Equal(208, textures.Count);
        Assert.Equal(13, textures.Count(texture => texture.MipChain.Count > 0));
        foreach (var texture in textures.Where(texture => texture.MipChain.Count > 0))
        {
            Assert.Equal(0x1106u, texture.FilterAddressing);
            Assert.Equal(1 + (int)((texture.Tex1Low >> 2) & 7), texture.MipChain.Count);
            Assert.Equal(texture.Pixels, texture.MipChain[0].Pixels);
            for (var level = 0; level < texture.MipChain.Count; level++)
            {
                var mip = texture.MipChain[level];
                Assert.Equal((texture.Width >> level, texture.Height >> level), (mip.Width, mip.Height));
                Assert.Equal((mip.Width * mip.Height * texture.Depth + 7) / 8, mip.PackedIndices.Length);
                Assert.Equal(mip.Width * mip.Height * 4, mip.Pixels.Length);
            }
        }
        // Last-level center texels read directly from their original index streams and CSM1 palettes.
        CheckLast("Foun_CG_floor_Grate_01.png", 16, 16, 0xbb, [53, 53, 53, 65]);
        CheckLast("Foun_CG_Walkway_Grating_03.png", 16, 16, 0xa0, [2, 2, 2, 0]);
        CheckLast("Foun_CG_Wall_Grating_01.png", 8, 8, 0x2a, [98, 100, 108, 126]);
        CheckLast("Foun_CG_Wall_01.png", 8, 16, 0x0a, [23, 25, 25, 1]);

        void CheckLast(string name, int width, int height, byte packed, byte[] color)
        {
            var texture = Assert.Single(textures, item => item.Name == name);
            var level = texture.MipChain[^1];
            Assert.Equal((width, height), (level.Width, level.Height));
            var center = height / 2 * width + width / 2;
            Assert.Equal(packed, level.PackedIndices.Span[center * texture.Depth / 8]);
            Assert.Equal(color, level.Pixels.Slice(center * 4, 4).ToArray());
        }
    }

    private static void AssertDictionary(RenderWareBspNativeSource source, string texPath)
    {
        Assert.NotNull(source.TextureDictionary);
        Assert.True(File.ReadAllBytes(texPath).AsSpan().SequenceEqual(source.TextureDictionary.Encoded.Span));
    }

    private static RenderWareBspNativeSource Parse(string path)
    {
        var source = new FileSystemAssetSource(path);
        var doc = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.RenderWareBsp, CancellationToken = TestContext.Current.CancellationToken
        });
        return Assert.IsType<RenderWareBspNativeSource>(doc.NativeSource);
    }
}
