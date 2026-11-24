using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaCartridgeFolderTests(TestPaths paths)
{
    [Fact]
    public async Task FolderAndCartridgeShareAllRosterIdentitiesAndRetainOriginalOutfitColors()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(path is null, "Retail THPS2 GBA cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(path)!), token);
        await using var folder = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var opened = folder.OpenFolderGbaCartridge(path, token);
        Assert.NotNull(opened);
        var roster = Roster(opened);
        Assert.Equal(15, roster.Length);
        var references = roster.Select(folder.GetReference).ToArray();
        Assert.Equal(15, references.Distinct().Count());
        folder.CompleteScan();
        await using var retained = folder.AcquireLease();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await folder.DisposeAsync();
        await using var cartridge = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var direct = cartridge.BorrowArchive();
        Assert.NotNull(direct);
        Assert.Equal(references, Roster(direct).Select(cartridge.GetReference).ToArray());

        var rom = roster[0].TryReadCompanion(GbaLevelCarver.RomEntryName);
        Assert.NotNull(rom);
        var model = GbaSkaterModel.TryLocate(rom);
        Assert.NotNull(model);
        for (var i = 0; i < roster.Length; i++)
        {
            var offset = model.CharacterTableOffset + i * GbaSkaterModel.CharacterRecordSize;
            Assert.True(rom.AsSpan(offset, GbaSkaterModel.CharacterRecordSize).SequenceEqual(roster[i].ReadBytes()));
            Assert.NotNull(GbaSkaterModel.TryGetMaterialColors(rom, model, i, 0));
        }
        var tony = GbaSkaterModel.TryGetMaterialColors(rom, model, 0, 0)!;
        var spiderMan = GbaSkaterModel.TryGetMaterialColors(rom, model, 13, 0)!;
        Assert.False(tony.SelectMany(color => color).SequenceEqual(spiderMan.SelectMany(color => color)));
    }

    private static ArchiveAssetSource[] Roster(ArchiveAssetBackend archive) =>
        archive.Entries.Where(entry => entry.FullName.EndsWith(".chr.gba", StringComparison.OrdinalIgnoreCase))
            .Select(entry => new ArchiveAssetSource(archive, entry)).ToArray();
}
