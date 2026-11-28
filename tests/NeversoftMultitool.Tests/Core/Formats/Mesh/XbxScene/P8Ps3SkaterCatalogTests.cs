// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class P8Ps3SkaterCatalogTests(TestPaths paths)
{
    private static readonly string[] BodyIds =
    [
        "hawk", "adams", "burnquist", "dollin", "huston", "margera", "mullen", "rodriguez", "sheckler",
        "song", "vallely", "williams", "barker", "hosoi", "staab", "zombie", "lee"
    ];

    [Fact]
    public void OriginalMenuOrderAndAnimationBindingsComeFromTheSelectedPs3Packages()
    {
        var token = TestContext.Current.CancellationToken;
        var (root, data, profile) = Retail();
        var catalog = Assert.IsType<P8Ps3SkaterCatalog>(P8Ps3SkaterCatalog.Find(root, token));
        Assert.Equal(profile, catalog.ProfilePath);
        Assert.Equal(32, catalog.Profiles.Count);
        Assert.Equal(BodyIds, catalog.Entries.Select(static actor => actor.Id));
        Assert.False(Assert.IsType<P8Ps3SkaterCatalog.Profile>(catalog.FindProfile("custom_story")).IsPro);
        Assert.NotNull(catalog.FindProfile("Beaver Mascot"));
        Assert.Null(catalog.FindEntry("Beaver Mascot"));
        Assert.Null(catalog.FindProfile("unlisted"));
        var hawk = Assert.IsType<P8Ps3SkaterCatalog.Entry>(catalog.FindEntry("Pro_Hawk"));
        Assert.Same(hawk, catalog.FindEntry("Tony Hawk"));
        Assert.Equal("pro_hawk.skin.ps3", hawk.Skin.EntryName, ignoreCase: true);
        Assert.Equal(Vector3.One, hawk.Scale);
        Assert.Equal("0059B561.ske.ps3", hawk.Skeleton.EntryName, ignoreCase: true);
        Assert.Equal("human.ske.ps3", hawk.AnimationSkeleton.EntryName, ignoreCase: true);
        Assert.Equal("PedM_Idle00_xx", hawk.IdleName);
        Assert.Equal("PedM_Idle00_xx.ska.ps3", hawk.Idle.EntryName);
        Assert.Equal(1888, hawk.Idle.ReadBytes().Length);
        Assert.Equal(2048, hawk.RotationTable.ReadBytes().Length);
        Assert.Equal(2048, hawk.TranslationTable.ReadBytes().Length);
        Assert.Equal(new Vector3(.77f), catalog.FindEntry("Nyjah Huston")!.Scale);
        Assert.Same(hawk.Idle, catalog.FindEntry("dollin")!.Idle);
        Assert.Equal("pro_stevie.skin.ps3", catalog.FindEntry("Stevie Williams")!.Skin.EntryName, ignoreCase: true);
        Assert.Equal("gped_jason_lee.skin.ps3", catalog.FindEntry("Jason Lee")!.Skin.EntryName, ignoreCase: true);
        Assert.Equal(profile, P8Ps3SkaterCatalog.FindProfilePath(data, token));
    }

    [Fact]
    public void BorrowedProfileIsTheOriginalMemberAndReturnedSkaterAssetsSurviveItsRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, _, profile) = Retail();
        P8Ps3SkaterCatalog.Entry hawk;
        var primary = ArchiveAssetBackend.TryOpen(profile);
        Assert.NotNull(primary);
        using (primary.FileSystem)
        {
            var catalog = Assert.IsType<P8Ps3SkaterCatalog>(P8Ps3SkaterCatalog.ReadArchive(primary, token));
            var source = Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
            Assert.Same(primary, source.Backend);
            Assert.Equal(0x2EC015C2u, source.Entry.PakFullNameChecksum);
            Assert.Contains(source.Entry, primary.Entries);
            hawk = Assert.IsType<P8Ps3SkaterCatalog.Entry>(catalog.FindEntry("hawk"));
        }
        Assert.Equal(11464, hawk.Skeleton.ReadBytes().Length);
        Assert.Equal(11464, hawk.AnimationSkeleton.ReadBytes().Length);
        Assert.True(File.Exists(hawk.Skin.FileSystemPath));
    }

    [Theory]
    [InlineData("human", true)]
    [InlineData("other", false)]
    public void RepeatedOriginalSkeletonDeclarationsMustAgree(string secondRig, bool agrees)
    {
        var doc = new QbFile
        {
            Tokens =
            [
                Name("viewer"), Token(QbTokenType.Equals), Token(QbTokenType.StartStruct),
                Name("SkeletonName"), Token(QbTokenType.Equals), Name("human"),
                Name("SkeletonName"), Token(QbTokenType.Equals), Name(secondRig), Token(QbTokenType.EndStruct)
            ]
        };
        var viewer = new Thps3ProQb(doc, TestContext.Current.CancellationToken).RequireGlobal("viewer");
        Assert.Equal(agrees ? Key.HashLower("human") : (uint?)null, P8Ps3SkaterCatalog.SingleName(viewer, "SkeletonName"));
    }

    [Fact]
    public void IncompleteOriginalQuartetCannotBorrowAnotherDirectorysSkinCompanions()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-ps3-skater-");
        try
        {
            var folder = root.CreateSubdirectory("models/player");
            var other = root.CreateSubdirectory("models/other");
            foreach (var part in new[] { "skin", "tex", "tvx" })
            {
                File.WriteAllBytes(Path.Combine(folder.FullName, $"one.{part}.ps3"), [1]);
            }
            File.WriteAllBytes(Path.Combine(other.FullName, "one.skiv.ps3"), [2]);
            Assert.Null(P8Ps3SkaterSources.Skin(root.FullName, "models/player/one.skin"));
            File.WriteAllBytes(Path.Combine(folder.FullName, "one.skiv.ps3"), [3]);
            Assert.NotNull(P8Ps3SkaterSources.Skin(root.FullName, "models/player/one.skin"));
            Assert.Null(P8Ps3SkaterSources.Skin(root.FullName, "models/other/../player/one.skin"));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => P8Ps3SkaterCatalog.Find(root.FullName, cancellation.Token));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private (string Root, string Data, string Profile) Retail()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var root = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)");
        var data = Path.Combine(root, "PS3_GAME", "USRDIR", "DATA");
        var profile = Path.Combine(data, "PAK", "qb.pak.ps3");
        Assert.SkipWhen(!File.Exists(profile), "Original Project 8 PS3 packages unavailable");
        return (root, data, profile);
    }

    private static QbToken Name(string name) => new() { Type = QbTokenType.Name, NameChecksum = Key.HashLower(name) };
    private static QbToken Token(QbTokenType type) => new() { Type = type };
}
