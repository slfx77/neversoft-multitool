using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3ProOutfitResolverTests(TestPaths paths)
{
    private const string Prefix = "nmt-outfit-";
    private const string Skin = "models/male/body.skn";
    private const string Tex = "models/male/body.tex";
    private const string Logo = "textures/logos/logo.png";
    private static readonly Thps3ProTextureSwap Swap = new("textures/logos", "old.png", "logo.png");
    private static readonly Thps3ProAppearanceSources Appearance = new(Skin,
        [new Thps3ProPart("torso", "shirt", true, null, null, null, [Swap])], []);
    private static readonly Thps3ProProfile Profile = new("Tony", "hawk", "appearance", "goofy", true, false,
        new Thps3ProBody("male", "base", "options", "anims", "cas_male.pre", "cas_male_fe.pre"), [], null, null);

    [CorpusFact]
    public void RetailHeadCallbacksSelectTheAuthoredToneAndReplacementArtwork()
    {
        var name = paths.ResolveBuildName("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)");
        var path = Path.Combine(paths.SampleBuildsDir ?? "", name, "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(path), "THPS3 PS2 retail scripts are unavailable.");
        var source = new FileSystemAssetSource(path);
        var token = TestContext.Current.CancellationToken;
        var roster = Thps3ProRoster.Read(ScriptAssetParser.ParseQb(source, token), token);
        var scripts = Thps3ProParts.ReadBeside(source, token);
        var heads = new Dictionary<string, Thps3ProPart>();
        foreach (var profile in roster.Where(row => row.Id != "custom"))
        {
            var appearance = scripts.Resolve(profile, token);
            foreach (var part in appearance.Parts)
            {
                Assert.True(part.Matched && (part.TargetScript is null || part.CallbackResolved),
                    $"{profile.Id}/{part.Slot}: {part.Description} ({part.TargetScript})");
                if (part.Slot == "head") heads.Add(profile.Id, part);
            }
        }
        Assert.Null(heads["hawk"].SkinColor);
        Assert.Equal(new Thps3ProHsv(0, 0, 78), heads["glifberg"].SkinColor);
        Assert.Empty(heads["glifberg"].TextureReplacements);
        Assert.False(heads["caballero"].ResetsScale);
        Assert.Equal(4, heads["caballero"].TextureReplacements.Count);
        Assert.Contains(heads["caballero"].TextureReplacements, swap => swap.ImageDirectory == "textures/skater_m" &&
            swap.Replace == "CS_NH_M_wht_hand.png" && swap.With == "CS_NH_M_bwn_hand.png");
        Assert.Contains(heads["campbell"].TextureReplacements, swap => swap.With == "CS_NH_campbell_arm.png");
        Assert.Equal(new Thps3ProHsv(0, 0, 76), heads["carrera"].SkinColor);
        Assert.True(heads["carrera"].ResetsScale);
        Assert.Contains(heads["carrera"].TextureReplacements, swap => swap.With == "CS_NH_carrera_leg_32.png");
        Assert.True(heads["steamer"].ResetsScale);
        Assert.Contains(heads["margera"].TextureReplacements, swap => swap.With == "CS_NN_Bam_torso.png");
        Assert.Equal(new Thps3ProHsv(0, 0, 78), heads["margera"].SkinColor);
        var rowley = Assert.Single(roster, profile => profile.Id == "rowley");
        var factors = Thps3ProBodyWeight.ReadScaleMode(scripts.ScalingScript, rowley.ScalingMode);
        Assert.Equal(3, factors.Count);
        Assert.Equal(new Vector3(1.025f), factors[NeversoftMultitool.Core.QbKey.QbKey.HashLower("head")]);
        Assert.Equal(Vector3.One, factors[NeversoftMultitool.Core.QbKey.QbKey.HashLower("neck")]);
        Assert.Equal(Vector3.One, factors[NeversoftMultitool.Core.QbKey.QbKey.HashLower("brain")]);
    }

    [Fact]
    public void LooseOutfitRequiresTheAuthoredPathAndCompanionInTheSameLayout()
    {
        var temp = Directory.CreateTempSubdirectory(Prefix);
        try
        {
            var script = Write("Scripts/skater_profile.qb", 0);
            Write(Skin, 1);
            Write("pre/cas_male_fe/" + Tex, 2);
            Write("wrong/" + Logo, 3);
            var missingTex = Assert.Throws<InvalidDataException>(() => Resolve(script));
            Assert.Contains(Tex, missingTex.Message, StringComparison.OrdinalIgnoreCase);
            Write(Tex, 4);
            var missingLogo = Assert.Throws<InvalidDataException>(() => Resolve(script));
            Assert.Contains(Logo, missingLogo.Message, StringComparison.OrdinalIgnoreCase);
            Write(Logo, 5);
            var outfit = Resolve(script);
            Assert.Equal(new byte[] { 1 }, outfit.BaseMesh.Skin);
            Assert.Equal(new byte[] { 4 }, outfit.BaseMesh.Tex);
            Assert.Equal(new byte[] { 5 }, Assert.Single(outfit.Textures).Bytes);

            FileSystemAssetSource Write(string relative, byte value)
            {
                var file = Path.Combine(temp.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, [value]);
                return new FileSystemAssetSource(file);
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), Prefix);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackageLogoDuplicatesMustHaveIdenticalOriginalBytes(bool conflicting)
    {
        var temp = Directory.CreateTempSubdirectory(Prefix);
        try
        {
            var qb = Path.Combine(temp.FullName, "qb.pre");
            File.WriteAllBytes(qb, CompressedPreRetainedFixture.Simple(2, ("scripts/skater_profile.qb", [0], false)));
            var body = Path.Combine(temp.FullName, "cas_male.pre");
            File.WriteAllBytes(body, CompressedPreRetainedFixture.Simple(2, (Skin, [1], false), (Tex, [2], false),
                (Logo, [3], false), (Logo.ToUpperInvariant(), [conflicting ? (byte)4 : (byte)3], true)));
            var archive = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(qb));
            using var owner = archive.FileSystem;
            var script = new ArchiveAssetSource(archive, Assert.Single(archive.Entries));
            if (conflicting)
                Assert.Contains(Logo, Assert.Throws<InvalidDataException>(() => Resolve(script)).Message,
                    StringComparison.OrdinalIgnoreCase);
            else
                Assert.Equal(new byte[] { 3 }, Assert.Single(Resolve(script).Textures).Bytes);
            File.Delete(body);
            Assert.Equal(new byte[] { 0 }, script.ReadBytes());
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), Prefix);
        }
    }

    [CorpusFact]
    public void TonyFromNestedRetailQbReadsOriginalGameplayMeshesAndAllEightReplacementImages()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build));
        var wadPath = Path.Combine(install, "SKATE3.WAD");
        var loose = Path.Combine(install, "SKATE3");
        Assert.SkipWhen(!File.Exists(wadPath) || !Directory.Exists(Path.Combine(loose, "Textures")),
            "The retail THPS3 PS2 WAD and extracted artwork are unavailable.");
        var token = TestContext.Current.CancellationToken;
        var wad = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(wadPath));
        using var wadOwner = wad.FileSystem;
        var archive = Assert.IsType<ArchiveAssetBackend>(wad.TryOpenNested(Assert.Single(wad.FindAllByName("qb.pre")), token));
        using var qbOwner = archive.FileSystem;
        var profileScript = Script("skater_profile.qb");
        var tony = Assert.Single(Thps3ProRoster.Read(ScriptAssetParser.ParseQb(profileScript, token), token), p => p.Id == "hawk");
        string[] names = ["iniskater.qb", "iniskater_shared.qb", "boardselect.qb", "cas.qb"];
        var options = new Thps3ProParts(names.Select(n => ScriptAssetParser.ParseQb(Script(n), token)), token);
        var outfit = Thps3ProOutfitResolver.Resolve(profileScript, tony, options.Resolve(tony, token), token);
        Assert.Equal(new[] { "torso", "legs" }, outfit.Parts.Select(p => p.Slot));
        foreach (var mesh in outfit.Parts.Prepend(outfit.BaseMesh))
        {
            Assert.Equal(Original(mesh.Path), mesh.Skin);
            Assert.Equal(Original(Path.ChangeExtension(mesh.Path, ".tex")), mesh.Tex);
        }
        Assert.Equal(8, outfit.Textures.Count);
        Assert.Contains(outfit.Textures, image => image.Path.Equals("textures/boards/HawkB01.png", StringComparison.OrdinalIgnoreCase));
        foreach (var image in outfit.Textures)
            Assert.Equal(Original(image.Path), image.Bytes);

        ArchiveAssetSource Script(string name) => new(archive, Assert.Single(archive.FindAllByName(name)));
        byte[] Original(string name) => File.ReadAllBytes(Assert.IsType<string>(FileSystemAssetSource.FindRelativeFile(loose, name)));
    }

    private static Thps3ProOutfitAssets Resolve(AssetSource script)
        => Thps3ProOutfitResolver.Resolve(script, Profile, Appearance, TestContext.Current.CancellationToken);
}
