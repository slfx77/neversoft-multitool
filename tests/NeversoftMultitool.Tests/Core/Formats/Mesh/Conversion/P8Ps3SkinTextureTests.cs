using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3SkinTextureTests(TestPaths paths)
{
    [Theory]
    [InlineData("hero.skin.ps3", "hero.tex.ps3", "hero.tvx.ps3", true)]
    [InlineData("hero.skin.skin.ps3", "hero.tex.stex.ps3", "hero.tex.vstex.ps3", true)]
    [InlineData("hero.skin.skin.ps3", "hero.tex.stex.ps3", "hero.tex.692F8667.ps3", true)]
    [InlineData("hero.skin.ps3", "hero.tex.ps3", "../other/hero.tvx.ps3", false)]
    [InlineData("hero.skin.ps3", "../other/hero.tex.ps3", "hero.tvx.ps3", false)]
    public void ArchiveSkinResolvesItsOwnDescriptorAndPixels(
        string skinName, string dictionaryName, string payloadName, bool expected)
    {
        ArgumentNullException.ThrowIfNull(skinName);
        ArgumentNullException.ThrowIfNull(dictionaryName);
        ArgumentNullException.ThrowIfNull(payloadName);

        static string AssetPath(string name) => name.StartsWith("../", StringComparison.Ordinal)
            ? name[3..]
            : "selected/" + name;

        var (wadPath, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            (AssetPath(skinName), [0x01]),
            (AssetPath(dictionaryName), ThawXenSkinTextureOwnerTests.BuildSinglePs3ArgbDictionary()),
            (AssetPath(payloadName), [0xFF, 0xBA, 0xDC, 0xAB]));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend.FindByPath(AssetPath(skinName));
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry);
            var resolve = NextGenSkinTextures.FromPs3Skin(source, source.EntryName);
            if (expected)
            {
                Assert.NotNull(resolve);
                var png = resolve(0x12345678);
                Assert.NotNull(png);
                Assert.Same(png, resolve(0x12345678));
            }
            else
            {
                Assert.Null(resolve);
            }
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [CorpusFact]
    public void RetailTonyDiffuseSamplersResolveFromHisLooseTexturePair()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var skin = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "MODELS", "SKATER_PRO", "pro_hawk.skin.ps3");
        Assert.SkipWhen(!File.Exists(skin), "Retail Project 8 PS3 model unavailable");
        var source = new FileSystemAssetSource(skin);
        var resolve = NextGenSkinTextures.FromPs3Skin(source, source.EntryName);
        Assert.NotNull(resolve);
        uint[] diffuseMaps = [0xC3B1787B, 0x6F351C12, 0xB17B5997, 0xE101E245, 0x318D4B77, 0xDA81BF15];
        Assert.All(diffuseMaps, checksum => Assert.NotNull(resolve(checksum)));
        Assert.Null(resolve(0xDEADBEEF));
    }
}
