using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsCartridgeFolderTests(TestPaths paths)
{
    private const string Sk8land = "Tony Hawk's American Sk8land (2005-10-1, DS - Final)";
    private const string Jam = "Tony Hawk's Downhill Jam (2006-10-24, DS - Final)";
    private const string Ground = "Tony Hawk's Proving Ground (2007-8-13, DS - Final)";
    private const string Sk8landRom = "Tony Hawk's American Sk8land (USA).nds";
    private const string JamRom = "Tony Hawk's Downhill Jam (USA).nds";
    private const string MainGob = "vvobj/generated/gob/main.gob";

    [CorpusTheory]
    [InlineData(Sk8land, Sk8landRom, MainGob, 8)]
    [InlineData(Jam, JamRom, MainGob, 7)]
    [InlineData(Ground, "Tony Hawk's Proving Ground (USA).nds", "gob/mainUS.gob", 8)]
    public async Task FolderAndDirectParkRowsAgreeAndOwnTheirRenderableSource(string build, string file,
        string gobPath, int expectedCount)
    {
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path is null, $"{build} cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(path)!), token);
        await using var folder = new ExploreSourceLifetime(session.Current!);
        var cart = folder.OpenFolderArchive(path, token, ".nds", ArchiveAssetType.Nds);
        Assert.NotNull(cart);
        var parks = NdsLevelCatalog.ReadCartridge(cart, folder, token).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedCount, parks.Length);
        Assert.Equal(expectedCount, parks.Select(p => p.SetId).Distinct().Count());
        var identities = parks.Select(p => folder.GetReference(p.Source)).ToArray();
        var firstTile = await MeshThumbnailContentKey.ForNdsLevelAsync(parks[0].Source, identities[0], "DS level", 96, token);
        Assert.NotNull(firstTile);
        Assert.NotEqual(firstTile, await MeshThumbnailContentKey.ForNdsLevelAsync(parks[1].Source, identities[1], "DS level", 96, token));
        folder.CompleteScan();
        await using var accepted = folder.AcquireLease();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await folder.DisposeAsync();

        await using var direct = new ExploreSourceLifetime(session.Current!);
        var root = direct.BorrowArchive();
        Assert.NotNull(root);
        var gob = direct.OpenNested(root, root.FindByPath(gobPath)!, token);
        Assert.NotNull(gob);
        var rows = NdsLevelCatalog.FromScannedPieces(ScanParkPieces(gob, token), token)
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        Assert.Equal(parks.Select(p => (p.SetId, p.Name, p.Pieces, p.Groups, p.Triangles)),
            rows.Select(p => (p.SetId, p.Name, p.Pieces, p.Groups, p.Triangles)));
        Assert.Equal(identities, rows.Select(p => direct.GetReference(p.Source)));
        Assert.Equal(firstTile, await MeshThumbnailContentKey.ForNdsLevelAsync(rows[0].Source,
            direct.GetReference(rows[0].Source), "DS level", 96, token));

        // The accepted folder export still has its original geometry, naming code, texture bank and optional sky.
        var naming = NdsModelNaming.For(gob.FileSystem);
        var sets = NdsLevelComposer.GroupSets(gob.FileSystem, token);
        var park = parks.First(p => NdsLevelComposer.ResolveSkySetId(p.SetId, naming.Sets, sets.Keys).HasValue);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = park.Source, FileName = park.Source.EntryName, OutputStem = park.Name,
            SourceKind = ModelSourceKind.NdsLevel, CancellationToken = token
        });
        Assert.Equal(park.SetId, Assert.Single(document.NativeMetadata.OfType<NdsLevelCompositionMetadata>()).SetId);
        Assert.NotEmpty(document.Textures);
        Assert.Contains(document.Meshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Contains(document.Meshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
    }

    [CorpusFact]
    public async Task TwoCartsInOneFolderRetainIndependentNestedSourceIdentities()
    {
        var first = paths.FindSampleFile(Sk8land, Sk8landRom);
        var second = paths.FindSampleFile(Jam, JamRom);
        Assert.SkipWhen(first is null || second is null || paths.SampleBuildsDir is null, "Retail DS cartridges unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(paths.SampleBuildsDir!), token);
        await using var owner = new ExploreSourceLifetime(session.Current!);
        foreach (var path in new[] { first!, second! })
        {
            var cart = owner.OpenFolderArchive(path, token, ".nds", ArchiveAssetType.Nds);
            Assert.NotNull(cart);
            var gob = owner.OpenNested(cart, cart.FindByPath(MainGob)!, token);
            Assert.NotNull(gob);
            var piece = new ArchiveAssetSource(gob, NdsLevelComposer.GroupSets(gob.FileSystem, token).First().Value[0].Entry);
            Assert.Equal(new Uri(Path.GetFullPath(path)).AbsoluteUri, owner.GetReference(piece).SourceId);
        }
    }

    private static IEnumerable<NdsLevelCatalog.Piece> ScanParkPieces(ArchiveAssetBackend gob, CancellationToken token)
    {
        var naming = NdsModelNaming.For(gob.FileSystem);
        foreach (var (set, members) in NdsLevelComposer.GroupSets(gob.FileSystem, token))
        {
            if (!naming.Sets.TryGetValue(set, out var name) || !NdsSetNames.IsLevel(name)) continue;
            foreach (var (id, entry) in members)
            {
                token.ThrowIfCancellationRequested();
                var source = new ArchiveAssetSource(gob, entry);
                if (NdsLevelCatalog.ReadGeometry(source) is { } geometry)
                    yield return new(source, naming.StemFor(set, id) ?? source.EntryName, geometry.Groups, geometry.Triangles);
            }
        }
    }
}
