using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class Thps3SkaterIdleSourceTests(TestPaths paths)
{
    private const string Clip = "anims/skater_m/skater_m_Idle.ska";
    private const string Skin = "models/skater_m/skater_m.skn";
    private const string TempPrefix = "nmt-skater-idle-";

    [Fact]
    public void LooseModelFindsExactIdleBesideItOrInRetailLayout()
    {
        var temp = Directory.CreateTempSubdirectory(TempPrefix);
        try
        {
            var model = Write("pre/cas_male/" + Skin, 0);
            Write("pre/anims/anims/skater_m/skater_m_AirIdle.ska", 2);
            Assert.Null(Resolve(model));
            Write("pre/anims/" + Clip, 3);
            Assert.Equal(new byte[] { 3 }, Resolve(model)?.ReadBytes());
            Assert.Equal(new byte[] { 3 }, Resolve(Write("pre/cas_male_fe/" + Skin, 0))?.ReadBytes());
            Write("SKATE3/pre/anims/" + Clip, 6);
            Assert.Equal(new byte[] { 6 }, Resolve(Write("SKATE3/" + Skin, 0))?.ReadBytes());
            Write("pre/cas_male/models/skater_m/skater_m_Idle.ska", 4);
            Assert.Equal(new byte[] { 4 }, Resolve(model)?.ReadBytes());
            Assert.Null(Resolve(Write("pre/cas_male/models/skater_m/unrelated.skn", 5)));

            FileSystemAssetSource Write(string relative, byte value)
            {
                var path = Path.Combine(temp.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [value]);
                return new FileSystemAssetSource(path);
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), TempPrefix);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StandalonePreRequiresAUniqueQualifiedSiblingClip(bool duplicate)
    {
        var temp = Directory.CreateTempSubdirectory(TempPrefix);
        try
        {
            var modelPath = Path.Combine(temp.FullName, "cas_male.pre");
            File.WriteAllBytes(modelPath, CompressedPreRetainedFixture.Simple(2, (Skin, [0], false)));
            File.WriteAllBytes(Path.Combine(temp.FullName, "anims.pre"), CompressedPreRetainedFixture.Simple(2,
                (Clip, [1, 2], true), (duplicate ? Clip.ToUpperInvariant() : "other/skater_m_Idle.ska", [9], false)));
            var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(modelPath));
            using var modelOwner = backend.FileSystem;
            var model = new ArchiveAssetSource(backend, Assert.Single(backend.Entries));
            var result = Resolve(model);
            if (duplicate) Assert.Null(result);
            else Assert.Equal(new byte[] { 1, 2 }, result?.ReadBytes());
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), TempPrefix);
        }
    }

    [Fact]
    public void RetailWadResolvesOriginalIdleFromItsSiblingPre()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var folder = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build));
        var wadPath = Path.Combine(folder, "SKATE3.WAD");
        var looseClip = Path.Combine(folder, "SKATE3/pre/anims", Clip);
        Assert.SkipWhen(!File.Exists(wadPath) || !File.Exists(looseClip), "The retail THPS3 PS2 WAD and extracted idle are unavailable.");
        var root = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(wadPath));
        using var owner = root.FileSystem;
        var modelPre = Assert.Single(root.FindAllByName("cas_male.pre"));
        var animPre = Assert.Single(root.FindAllByName("anims.pre"));
        var models = Assert.IsType<ArchiveAssetBackend>(root.TryOpenNested(modelPre, TestContext.Current.CancellationToken));
        using var modelOwner = models.FileSystem;
        var anims = Assert.IsType<ArchiveAssetBackend>(root.TryOpenNested(animPre, TestContext.Current.CancellationToken));
        using var animOwner = anims.FileSystem;
        var model = new ArchiveAssetSource(models, Assert.Single(models.FindAllByName("skater_m.skn")));
        var idle = Thps3SkaterIdleSource.FindNestedIdle(root, animPre, anims);
        Assert.NotNull(idle);
        Assert.Same(idle, Resolve(model, idle));
        var rootModel = Assert.Single(root.FindAllByName("skater_m.skn"));
        Assert.Same(idle, Resolve(new ArchiveAssetSource(root, rootModel), idle));
        Assert.Equal(File.ReadAllBytes(looseClip), idle.ReadBytes());
    }

    private static AssetSource? Resolve(AssetSource model, AssetSource? idle = null)
        => Thps3SkaterIdleSource.Resolve(model, idle, TestContext.Current.CancellationToken);
}
