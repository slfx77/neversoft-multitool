// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that a header check through a tile's source keeps the tile and records the bytes it read.</summary>
/// <remarks>
///     The PS1 trigger-library check reads 16 bytes of each file a boot script loads. Before December 9, 2026 it read them
///     from an observed cursor it then dropped, which counted as a failed read, so no Spider-Man level, no Spider-Man 2
///     level and no Tony Hawk object bank got a tile.
/// </remarks>
public sealed class MeshThumbnailIdentityPrefixTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The check returns the leading bytes and later reads and the key still go ahead.</summary>
    [Fact]
    public void AHeaderCheckLeavesTheTileReadable()
    {
        var source = new DdmObservedParserFixtureSource();
        source.Companions["library.psx"] = Bytes(40, 0);

        var token = TestContext.Current.CancellationToken;
        using var observed = new MeshThumbnailIdentitySource(source, token);
        observed.ReadBytes();
        Assert.Equal(Bytes(40, 0)[..16], observed.TryReadCompanionPrefix("library.psx", 16, token));
        Assert.Null(observed.TryReadCompanionPrefix("missing.psx", 16, token));
        Assert.NotNull(observed.TryReadCompanion("library.psx"));
        Assert.NotNull(observed.Complete(new AssetReference("source", "sample.ddm"), "recipe", 96));
    }

    /// <summary>A shorter companion returns all of its bytes.</summary>
    [Fact]
    public void AShortCompanionReturnsWhatItHas()
    {
        var source = new DdmObservedParserFixtureSource();
        source.Companions["short.psx"] = Bytes(5, 0);

        var token = TestContext.Current.CancellationToken;
        using var observed = new MeshThumbnailIdentitySource(source, token);
        observed.ReadBytes();
        Assert.Equal(Bytes(5, 0), observed.TryReadCompanionPrefix("short.psx", 16, token));
    }

    /// <summary>The bytes the check read change the key; bytes it did not read do not, and nor does absence alone.</summary>
    [Fact]
    public void TheReadBytesJoinTheKey()
    {
        var header = Key(Bytes(40, 0));
        Assert.NotNull(header);
        Assert.Equal(header, Key(Bytes(40, 0)));
        Assert.NotEqual(header, Key(Bytes(40, 1)));
        Assert.Equal(header, Key([.. Bytes(40, 0)[..16], .. Bytes(24, 7)]));
        Assert.NotEqual(header, Key(null));
    }

    /// <summary>A Spider-Man level whose trigger names a texture library parses through the tile's source with
    /// every texture the viewer's parse finds.</summary>
    [Fact]
    public void ASpiderManLevelParsesThroughTheTileSource()
    {
        var path = paths.FindSampleFile(SpiderMan, "dem4_g.psx");
        Assert.SkipWhen(path is null, $"dem4_g.psx from {SpiderMan} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var file = new FileSystemAssetSource(path!);
        using var observed = new MeshThumbnailIdentitySource(file, token);

        var tile = Parse(observed, path!);
        var view = Parse(file, path!);

        Assert.NotEmpty(tile.Textures);
        Assert.Equal(view.Textures.Count, tile.Textures.Count);
        Assert.NotNull(observed.Complete(new AssetReference("source", "CD/dem4_g.psx"), "recipe", 96));
    }

    private static ModelDocument Parse(AssetSource source, string path) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });

    /// <summary>Reads the primary, checks one header and completes the key.</summary>
    /// <param name="library">The library's bytes, or null when it is absent.</param>
    /// <returns>The completed key.</returns>
    private static ThumbnailCacheKey? Key(byte[]? library)
    {
        var source = new DdmObservedParserFixtureSource();
        if (library is not null)
        {
            source.Companions["library.psx"] = library;
        }

        var token = TestContext.Current.CancellationToken;
        using var observed = new MeshThumbnailIdentitySource(source, token);
        observed.ReadBytes();
        observed.TryReadCompanionPrefix("library.psx", 16, token);
        return observed.Complete(new AssetReference("source", "sample.ddm"), "recipe", 96);
    }

    private static byte[] Bytes(int length, byte seed) =>
        Enumerable.Range(0, length).Select(index => (byte)(index * 3 + seed)).ToArray();
}
