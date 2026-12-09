// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that a tile's source lists its neighbours as the original source does and records the listing.</summary>
/// <remarks>
///     A PS1 two-player bank, or a bank several levels share, takes its texture libraries from the trigger scripts of its
///     folder, which only a listing finds. Before December 9, 2026 a tile's source could not list, so those tiles lost
///     the textures of those libraries and were refused.
/// </remarks>
public sealed class MeshThumbnailIdentityListingTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps1Final = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2Final = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>The listing is the original source's, and the names it returned join the key.</summary>
    [Fact]
    public void AListingJoinsTheKey()
    {
        var both = Key("a_t.trg", "b_t.trg");
        Assert.NotNull(both);
        Assert.Equal(both, Key("a_t.trg", "b_t.trg"));
        Assert.NotEqual(both, Key("a_t.trg"));
        Assert.NotEqual(both, Key("a_t.trg", "c_t.trg"));
    }

    /// <summary>The bank or level parses through the tile's source with every texture the viewer's parse binds.</summary>
    /// <param name="build">The PS1 build.</param>
    /// <param name="fileName">The file.</param>
    [Theory]
    // Shared by lfa10_t to lfa18_t, each of which loads its own library ahead of it.
    [InlineData(SpiderMan, "lfa1_o.psx")]
    // skros_t's two-player boot script loads SkRos_L ahead of the reduced bank.
    [InlineData(Thps1Final, "skroso2.psx")]
    [InlineData(Thps2Final, "skven_o2.psx")]
    public void ABankParsesThroughTheTileSourceWithEveryTexture(string build, string fileName)
    {
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path is null, $"{fileName} from {build} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var file = new FileSystemAssetSource(path!);
        using var observed = new MeshThumbnailIdentitySource(file, token);

        var tile = Parse(observed, path!);
        var view = Parse(file, path!);

        Assert.NotEmpty(tile.Textures);
        Assert.Equal(view.Textures.Select(static texture => texture.NativeChecksum).Order(),
            tile.Textures.Select(static texture => texture.NativeChecksum).Order());
        Assert.NotNull(observed.Complete(new AssetReference("source", "CD/" + fileName), "recipe", 96));
    }

    /// <summary>
    ///     A variant level whose boot script selects another level's bank draws that bank's sky layers in its tile too.
    ///     Before December 9, 2026 the bank was found only on disk or in an archive, so l1a2a's level tile had no sky.
    /// </summary>
    [Fact]
    public void AVariantLevelKeepsItsAuthoredSkyThroughTheTileSource()
    {
        var path = paths.FindSampleFile(SpiderMan, "l1a2a_g.psx");
        Assert.SkipWhen(path is null, $"l1a2a_g.psx from {SpiderMan} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var file = new FileSystemAssetSource(path!);
        using var observed = new MeshThumbnailIdentitySource(file, token);

        // As the level tile and the viewer take it: with its placed objects, under its disc's executable.
        var engine = PsxEngineProfileResolver.Resolve(file, token);
        var tile = Parse(observed, path!, true, engine);
        var view = Parse(file, path!, true, engine);

        Assert.Contains(tile.Meshes, static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Equal(view.Meshes.Select(static mesh => mesh.Name).Order(StringComparer.Ordinal),
            tile.Meshes.Select(static mesh => mesh.Name).Order(StringComparer.Ordinal));
        Assert.Equal(view.Textures.Select(static texture => texture.NativeChecksum).Order(),
            tile.Textures.Select(static texture => texture.NativeChecksum).Order());
    }

    private static ModelDocument Parse(AssetSource source, string path, bool levelObjects = false,
        PsxEngineProfile? engine = null) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = levelObjects,
            PsxEngineProfile = engine,
            CancellationToken = TestContext.Current.CancellationToken
        });

    /// <summary>Reads the primary, lists the trigger scripts and completes the key.</summary>
    /// <param name="names">The neighbours the source lists.</param>
    /// <returns>The completed key.</returns>
    private static ThumbnailCacheKey? Key(params string[] names)
    {
        using var observed = new MeshThumbnailIdentitySource(new ListingSource(names),
            TestContext.Current.CancellationToken);
        observed.ReadBytes();
        Assert.Equal(names, observed.ListCompanions("_t.trg"));
        return observed.Complete(new AssetReference("source", "sample.psx"), "recipe", 96);
    }

    /// <summary>A source whose folder holds the given names.</summary>
    private sealed class ListingSource(string[] names) : AssetSource
    {
        public override string DisplayName => "folder/sample.psx";

        public override string EntryName => "sample.psx";

        public override byte[] ReadBytes() => [1, 2, 3];

        public override bool CompanionExists(string nameWithExtension) =>
            names.Contains(nameWithExtension, StringComparer.OrdinalIgnoreCase);

        public override byte[]? TryReadCompanion(string nameWithExtension) =>
            CompanionExists(nameWithExtension) ? [4] : null;

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => null;

        public override IReadOnlyList<string> ListCompanions(string suffix) =>
            names.Where(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}
