// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene;

public sealed class Thps4Ps2ShopCatalogTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    [Theory]
    [InlineData("folder")]
    [InlineData("profile")]
    [InlineData("pre")]
    [InlineData("pre-folder")]
    [InlineData("wad")]
    public void QualifiedRecipeResolvesEveryDeclaredComponentAndKeepsItsOwner(string layout)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        if (layout is "folder" or "profile")
        {
            fixture.WriteLoose();
        }
        else
        {
            fixture.WritePackages(layout == "wad");
        }
        var input = layout switch
        {
            "profile" => fixture.Profile,
            "pre" => fixture.Pre,
            "pre-folder" => Path.GetDirectoryName(fixture.Pre)!,
            "wad" => fixture.Wad,
            _ => fixture.Root
        };
        var token = TestContext.Current.CancellationToken;
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(input, token);
        Assert.NotNull(catalog);
        Assert.Equal(fixture.Data, catalog.DataDirectory);
        var entry = Assert.Single(catalog.Entries);
        Assert.Equal("jango", entry.Id);
        Assert.Same(entry, catalog.Find("JANGO"));
        Assert.Null(catalog.Find("hawk"));
        Assert.Equal("Jango Fett", entry.DisplayName);
        Assert.Equal("Idle_Jango", entry.IdleName);
        Assert.True(entry.Flipped);
        var first = catalog.ReadInputs(entry, token);
        AssertComponents(fixture, first);
        Assert.Equal(["body", "board"], first.Parts.Select(part => part.Slot));
        Assert.Equal("CS_NH_board_default.png", Assert.Single(first.Parts[1].Artwork).ReplaceTexture);
        Assert.Null(first.BodyShape);
        Assert.Null(first.Prop);
        var body = first.Parts[0].Skin;
        body.Bytes[0] = 99;
        Assert.Equal(fixture.Files[body.Path], catalog.ReadInputs(entry, token).Parts[0].Skin.Bytes);
        if (layout is "wad" or "pre" or "pre-folder")
        {
            var source = Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
            var reference = catalog.GetReference(source);
            var package = layout == "pre-folder" ? fixture.Pre : input;
            Assert.Equal(new Uri(Path.GetFullPath(package)).AbsoluteUri, reference.SourceId);
            Assert.NotNull(reference.OccurrenceId);
            Assert.EndsWith("scripts/skater_profile.qb", reference.Path);
            if (layout == "wad")
            {
                Assert.Contains("pre/qb.pre", reference.Path);
            }
        }
        Assert.Throws<ArgumentException>(() => catalog.ReadInputs(entry with { }, token));
        Assert.Throws<OperationCanceledException>(() => catalog.ReadInputs(entry, new CancellationToken(true)));
        catalog.Dispose();
        Assert.Throws<ObjectDisposedException>(() => catalog.ReadInputs(entry, token));
        if (catalog.ProfileSource is ArchiveAssetSource archived)
        {
            Assert.Throws<ObjectDisposedException>(() => catalog.GetReference(archived));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IncompleteFirstAppearanceDoesNotHideTheFollowingActor(bool includeHawkTextures)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.Files.Add("models/skater_m/body_hawk.skin.ps2", [1]);
        fixture.Files.Add("models/skater_m/body_hawk.cas.ps2", [2]);
        if (includeHawkTextures)
        {
            fixture.Files.Add("models/skater_m/body_hawk.tex.ps2", [3]);
        }
        fixture.WritePackages(wad: true);
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(fixture.Wad, TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        string[] expected = includeHawkTextures ? ["hawk", "jango"] : ["jango"];
        Assert.Equal(expected, catalog.Entries.Select(entry => entry.Id));
    }

    [Theory]
    [InlineData("models/skater_secret/skater_Jango.tex.ps2")]
    [InlineData("models/skater_m/board_hover.cas.ps2")]
    [InlineData("anims/standardkeyQ.bin")]
    [InlineData("anims/skateshop/Idle_Jango.ska.ps2")]
    public void MissingRequiredInputsDoNotAdvertiseACompleteActor(string missing)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.Files.Remove(missing);
        fixture.WriteLoose();
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(fixture.Root, TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        Assert.Empty(catalog.Entries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FolderAloneMayReplaceAnIncompleteExtractionWithItsCompleteDisc(bool borrowed)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad: true);
        fixture.Files.Remove("models/skater_secret/skater_Jango.tex.ps2");
        fixture.WriteLoose();
        var token = TestContext.Current.CancellationToken;
        using var owners = new BorrowedOwners();
        using var catalog = borrowed
            ? Thps4Ps2ShopCatalog.ReadFolder(fixture.Root, owners.Open, owners.Nested, token)
            : Thps4Ps2ShopCatalog.TryOpen(fixture.Root, token);
        Assert.NotNull(catalog);
        Assert.Single(catalog.Entries);
        Assert.Equal(fixture.Wad, catalog.PhysicalSource);
        Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
        using var explicitProfile = Thps4Ps2ShopCatalog.TryOpen(fixture.Profile, token);
        Assert.NotNull(explicitProfile);
        Assert.Empty(explicitProfile.Entries);
        Assert.IsType<FileSystemAssetSource>(explicitProfile.ProfileSource);
    }

    [Theory]
    [InlineData("scripts/skater_profile.qb")]
    [InlineData("pre/qb/scripts/skater_profile.qb")]
    [InlineData("pre/qb.pre")]
    public void FolderUsesItsDiscWhenThePreferredProfileOrPackageIsEmpty(string relative)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad: true);
        var empty = Path.GetFullPath(Path.Combine(fixture.Data, relative));
        Thps4Ps2ShopFixture.Write(empty, []);
        var token = TestContext.Current.CancellationToken;

        using var installed = Thps4Ps2ShopCatalog.TryOpen(fixture.Root, token);
        Assert.NotNull(installed);
        Assert.Equal(fixture.Wad, installed.PhysicalSource);
        Assert.Equal("jango", Assert.Single(installed.Entries).Id);
        using var owners = new BorrowedOwners();
        using var browsed = Thps4Ps2ShopCatalog.ReadFolder(fixture.Root, owners.Open, owners.Nested, token);
        Assert.NotNull(browsed);
        Assert.Equal(fixture.Wad, browsed.PhysicalSource);
        Assert.Equal("jango", Assert.Single(browsed.Entries).Id);

        Assert.Equal(empty, Thps4Ps2ShopCatalog.FindSourcePath(empty));
        Assert.Throws<InvalidDataException>(() => Thps4Ps2ShopCatalog.TryOpen(empty, token));
    }

    [Fact]
    public void BorrowedPreFolderKeepsItsProfileAndResolvesAdjacentPackages()
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad: false);
        fixture.WritePackages(wad: true);
        Thps4Ps2ShopFixture.Write(fixture.Profile, [0]);
        var input = Path.GetDirectoryName(fixture.Pre)!;
        var token = TestContext.Current.CancellationToken;
        using var owners = new BorrowedOwners();
        using var catalog = Thps4Ps2ShopCatalog.ReadFolder(input, OpenAdjacent, owners.Nested, token);
        Assert.NotNull(catalog);
        Assert.Equal(fixture.Pre, catalog.PhysicalSource);
        Assert.Equal(fixture.Data, catalog.DataDirectory);
        AssertComponents(fixture, catalog.ReadInputs(Assert.Single(catalog.Entries), token));
        var source = Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
        Assert.Equal(fixture.Pre, source.Backend.ArchivePath);
        catalog.Dispose();
        Assert.Equal(fixture.Files[Thps4Ps2ShopSources.ProfilePath], source.ReadBytes());

        ArchiveAssetBackend? OpenAdjacent(string path, CancellationToken ct)
        {
            Assert.Equal(input, Path.GetDirectoryName(path));
            return owners.Open(path, ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrEmptyPreFolderProfileDoesNotSelectAnotherOwner(bool empty)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WriteLoose();
        fixture.WritePackages(wad: true);
        var input = Directory.CreateDirectory(Path.GetDirectoryName(fixture.Pre)!).FullName;
        if (empty)
        {
            Thps4Ps2ShopFixture.Write(fixture.Pre, []);
        }
        var token = TestContext.Current.CancellationToken;
        Assert.Null(Thps4Ps2ShopCatalog.FindSourcePath(input));
        Assert.Null(Thps4Ps2ShopCatalog.TryOpen(input, token));
        Assert.Null(Thps4Ps2ShopCatalog.ReadFolder(input,
            (_, _) => throw new InvalidOperationException("Opened a different owner."),
            (_, _, _) => throw new InvalidOperationException("Opened a different owner."), token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitArchiveDoesNotSubstituteAnUnrelatedLooseRecipe(bool wad)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WriteLoose();
        fixture.Files.Remove("scripts/cas_skater_m.qb");
        fixture.WritePackages(wad);
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(wad ? fixture.Wad : fixture.Pre, TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        Assert.Empty(catalog.Entries);
        Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
    }

    [Fact]
    public void DuplicateArchiveProfileIsNotChosenByTableOrder()
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad: true, duplicateProfile: true);
        Assert.Throws<InvalidDataException>(() => Thps4Ps2ShopCatalog.TryOpen(fixture.Wad, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowedArchiveSurvivesCatalogRetirementAndForeignOccurrenceIsRefused(bool wad)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad);
        using var owners = new BorrowedOwners();
        var token = TestContext.Current.CancellationToken;
        var root = owners.Open(wad ? fixture.Wad : fixture.Pre, token);
        Assert.NotNull(root);
        using var catalog = Thps4Ps2ShopCatalog.ReadArchive(root, owners.Nested, token);
        Assert.NotNull(catalog);
        var entry = Assert.Single(catalog.Entries);
        AssertComponents(fixture, catalog.ReadInputs(entry, token));
        var source = Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
        var other = source.Backend.Entries.First(member => !ReferenceEquals(member, source.Entry));
        Assert.Throws<ArgumentException>(() => catalog.GetReference(new ArchiveAssetSource(source.Backend, other)));
        catalog.Dispose();
        Assert.NotEmpty(source.ReadBytes());
        Assert.NotEmpty(root.ReadEntryBytes(root.Entries[0]));
    }

    [Theory]
    [InlineData("SKATE3/scripts/skater_profile.qb")]
    [InlineData("data/scripts/skater_profile.qb")]
    [InlineData("SKATE4.exe")]
    [InlineData("SLUS_014.85")]
    public void OtherTitleAndPlatformPathsRemainUnclaimed(string path)
    {
        using var fixture = new Thps4Ps2ShopFixture();
        var input = Path.Combine(fixture.Root, path);
        Thps4Ps2ShopFixture.Write(input, [0]);
        Assert.Null(Thps4Ps2ShopCatalog.FindSourcePath(input));
        Assert.Null(Thps4Ps2ShopCatalog.TryOpen(input, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PreCanceledAdmissionDoesNotOpenBorrowedResources()
    {
        using var fixture = new Thps4Ps2ShopFixture();
        fixture.WritePackages(wad: true);
        Assert.Throws<OperationCanceledException>(() => Thps4Ps2ShopCatalog.ReadFolder(fixture.Root,
            (_, _) => throw new InvalidOperationException("Opened after cancellation."),
            (_, _, _) => throw new InvalidOperationException("Opened after cancellation."), new CancellationToken(true)));
    }

    [CorpusTheory]
    [InlineData("folder")]
    [InlineData("pre")]
    [InlineData("pre-folder")]
    [InlineData("wad")]
    public void OriginalShopPreservesRosterOrderAndDeclaredNativeInputsAcrossOwners(string layout)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS4 PS2 original inputs unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Retail));
        var data = Path.Combine(install, "SKATE4");
        var input = layout switch
        {
            "pre" => Path.Combine(data, "pre", "qb.pre"),
            "pre-folder" => Path.Combine(data, "pre"),
            "wad" => Path.Combine(install, "SKATE4.WAD"),
            _ => install
        };
        Assert.SkipWhen(layout is "folder" or "pre-folder" ? !Directory.Exists(input) : !File.Exists(input),
            "Selected retail owner unavailable.");
        using var catalog = Thps4Ps2ShopCatalog.TryOpen(input, TestContext.Current.CancellationToken);
        Assert.NotNull(catalog);
        string[] ids = ["hawk", "burnquist", "caballero", "campbell", "glifberg", "koston", "lasek", "margera",
            "mullen", "reynolds", "rowley", "steamer", "thomas", "eddie", "jango", "vallely", "jenna"];
        Assert.Equal(ids, catalog.Entries.Select(entry => entry.Id));
        var caballero = Assert.Single(catalog.Entries, row => row.Id == "caballero");
        Assert.NotNull(caballero.Prop);
        Assert.Equal("Idle_Caballero1", caballero.Prop.IdleName);
        Assert.EndsWith("Guitar.skin.ps2", caballero.Prop.Part.Skin.EntryName, StringComparison.OrdinalIgnoreCase);
        var hawk = Assert.Single(catalog.Entries, row => row.Id == "hawk");
        Assert.Contains(hawk.Parts, part => part.Slot == "skater_m_head");
        var daisy = Assert.Single(catalog.Entries, row => row.Id == "jenna");
        Assert.NotNull(daisy.BodyShape);
        Assert.Equal(.95f, daisy.BodyShape.ObjectScale);
        Assert.Contains(daisy.Parts, part => part.Slot == "shoes");
        var entry = Assert.Single(catalog.Entries, row => row.Id == "jango");
        Assert.Equal("Jango Fett", entry.DisplayName);
        Assert.Equal("Idle_Jango", entry.IdleName);
        Assert.True(entry.Flipped);
        var assets = catalog.ReadInputs(entry, TestContext.Current.CancellationToken);
        Assert.Equal(["body", "board"], assets.Parts.Select(part => part.Slot));
        var body = assets.Parts[0];
        var board = assets.Parts[1];
        Assert.Equal(293280, body.Skin.Bytes.Length);
        Assert.Equal(84384, body.Textures.Bytes.Length);
        var deck = Assert.Single(board.Artwork);
        Assert.Equal("CS_NH_board_default.png", deck.ReplaceTexture);
        AssertOriginal(body.Skin, "Models/Skater_Secret/skater_jango.skin.ps2");
        AssertOriginal(body.Textures, "Models/Skater_Secret/skater_jango.tex.ps2");
        AssertOriginal(board.Skin, "Models/Skater_m/board_hover.skin.ps2");
        AssertOriginal(assets.Skeleton, "Skeletons/human.ske");
        AssertOriginal(assets.DefaultPose, "pre/anims/anims/skater_basics/Default.ska.ps2");
        AssertOriginal(assets.Idle, "pre/skateshop/anims/skateshop/Idle_Jango.ska.ps2");
        AssertOriginal(deck.Image, "Textures/Boards/jangoB01.img.ps2");
        if (layout == "wad")
        {
            Assert.All(catalog.Entries.SelectMany(actor => actor.Parts), part =>
            {
                Assert.IsType<ArchiveAssetSource>(part.Skin);
                Assert.IsType<ArchiveAssetSource>(part.Textures);
                Assert.IsType<ArchiveAssetSource>(part.Cas);
                Assert.All(part.Artwork, swap => Assert.IsType<ArchiveAssetSource>(swap.Image));
            });
            Assert.IsType<ArchiveAssetSource>(caballero.Prop.Part.Skin);
        }

        void AssertOriginal(Thps4Ps2ShopCatalog.Asset asset, string relative)
        {
            var path = FileSystemAssetSource.FindRelativeFile(data, relative);
            Assert.NotNull(path);
            Assert.Equal(File.ReadAllBytes(path), asset.Bytes);
        }
    }

    private static void AssertComponents(Thps4Ps2ShopFixture fixture, Thps4Ps2ShopCatalog.Inputs inputs)
    {
        Thps4Ps2ShopCatalog.Asset[] assets = [inputs.Skeleton, inputs.DefaultPose, inputs.Idle, inputs.RotationTable,
            inputs.TranslationTable, .. inputs.Parts.Select(part => part.Skin), .. inputs.Parts.Select(part => part.Textures),
            .. inputs.Parts.Select(part => part.Cas), .. inputs.Parts.SelectMany(part => part.Artwork).Select(art => art.Image)];
        Assert.All(assets, asset => Assert.Equal(fixture.Files[asset.Path], asset.Bytes));
    }

    private sealed class BorrowedOwners : IDisposable
    {
        private readonly List<IDisposable> _owners = [];
        internal ArchiveAssetBackend? Open(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var backend = ArchiveAssetBackend.TryOpen(path);
            if (backend is not null)
            {
                _owners.Insert(0, backend.FileSystem);
            }
            return backend;
        }
        internal ArchiveAssetBackend? Nested(ArchiveAssetBackend parent, ArchiveEntry entry, CancellationToken token)
        {
            var backend = parent.TryOpenNested(entry, token);
            if (backend is not null)
            {
                _owners.Insert(0, backend.FileSystem);
            }
            return backend;
        }
        public void Dispose()
        {
            foreach (var owner in _owners)
            {
                owner.Dispose();
            }
        }
    }
}
