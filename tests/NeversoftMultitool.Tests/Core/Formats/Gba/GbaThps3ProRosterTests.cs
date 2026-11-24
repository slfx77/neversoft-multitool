// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaThps3ProRosterTests(TestPaths paths)
{
    private byte[] ReadCartridge()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2002-1-12, GBA - Final)",
            "Tony Hawk's Pro Skater 3 (USA, Europe).gba");
        Assert.SkipWhen(path == null, "Retail THPS3 GBA cartridge unavailable");
        return File.ReadAllBytes(path);
    }

    [Fact]
    public void OriginalRecordsResolveToTheNamedPlayerSelectOutfits()
    {
        var rom = ReadCartridge();
        var pros = GbaThps3ProRoster.Read(rom);
        string[] names = ["Tony Hawk", "Steve Caballero", "Kareem Campbell", "Rune Glifberg", "Eric Koston",
            "Bucky Lasek", "Bam Margera", "Rodney Mullen", "Chad Muska", "Andrew Reynolds", "Geoff Rowley",
            "Elissa Steamer", "Jamie Thomas", "Wolverine", "Shaun Palmer", "Mindy"];
        Assert.Equal(names, pros.Select(pro => pro.Name));
        Assert.Equal(Enumerable.Range(0, 17).Where(index => index != 13), pros.Select(pro => pro.Index));
        Assert.Equal("models/16_mindy.chr.gba", pros[^1].EntryName);
        Assert.Equal("models/00_tony_hawk.chr.gba", pros[0].EntryName);
        var faces = GbaThps3RiderModel.ReadFaces(rom, GbaThps3RiderModel.TryLocate(rom)!);

        using var stream = new MemoryStream(rom, writable: false);
        foreach (var pro in pros)
        {
            Assert.Equal(0x163E40 + pro.Index * 0x44, pro.RecordOffset);
            var record = rom.AsSpan(pro.RecordOffset, 0x44);
            Assert.Equal(pro, GbaThps3ProRoster.TryResolve(rom, record));
            Assert.Equal(pro.Name, GbaThps3ProRoster.ReadDisplayName(stream, record));
            Assert.Equal((pro.Index, 0), (pro.DeckRow, pro.DeckChoice));
        }

        AssertSelection(0, 0x081674A8, 0xC5, 212);
        AssertSelection(3, 0x08167730, 0xCD, 220);
        AssertSelection(11, 0x08167E08, 0xD3, 217);
        AssertSelection(14, 0x08167FD0, 0xE3, 216);
        AssertSelection(15, 0x08168054, 0x43, 196);
        AssertSelection(16, 0x081680C0, 0xD5, 217);

        void AssertSelection(int index, int listAddress, byte mask, int triangleCount)
        {
            var pro = Assert.Single(pros, entry => entry.Index == index);
            Assert.Equal((listAddress, mask, triangleCount),
                (pro.PartListAddress, pro.MaterialGroupMask, faces.Count(pro.DrawsFace)));
        }
    }

    [Fact]
    public void FirstAndLastRidersUseDifferentOriginalBodyAndBoardPages()
    {
        var rom = ReadCartridge();
        var pros = GbaThps3ProRoster.Read(rom);
        var tony = Page(pros[0]);
        var mindy = Page(pros[^1]);

        Assert.Contains(mindy.Parts, part => part.PartId == 6);
        Assert.DoesNotContain(tony.Parts, part => part.PartId == 6);
        var firstDeck = Assert.Single(tony.Parts, part => part.PartId == GbaRiderTexturePage.DeckPart);
        var lastDeck = Assert.Single(mindy.Parts, part => part.PartId == GbaRiderTexturePage.DeckPart);
        Assert.False(firstDeck.Pixels.AsSpan().SequenceEqual(lastDeck.Pixels));
        Assert.False(tony.ToRgba().AsSpan().SequenceEqual(mindy.ToRgba()));

        GbaRiderPage Page(GbaThps3ProRoster.Pro pro)
        {
            var page = GbaRiderTexturePage.TryBuildRider(rom, pro.PartListAddress, pro.DeckRow, pro.DeckChoice);
            Assert.NotNull(page);
            return page.Value;
        }
    }

    [Fact]
    public void CustomDuplicateDamagedAndUnrelatedInputsAreDeclined()
    {
        var rom = ReadCartridge();
        const int first = 0x163E40;
        const int size = GbaThps3ProRoster.RecordSize;
        using var stream = new MemoryStream(rom, writable: false);
        var custom = rom.AsSpan(first + 13 * size, size);
        Assert.Null(GbaThps3ProRoster.TryResolve(rom, custom));
        Assert.Null(GbaThps3ProRoster.ReadDisplayName(stream, custom));
        Assert.Null(GbaThps3ProRoster.TryResolve(rom, []));
        Assert.Empty(GbaThps3ProRoster.Read(rom.AsSpan(0, 0xC0)));

        rom.AsSpan(first, size).CopyTo(rom.AsSpan(first + size));
        Assert.Null(GbaThps3ProRoster.TryResolve(rom, rom.AsSpan(first, size)));
        Assert.Null(GbaThps3ProRoster.ReadDisplayName(stream, rom.AsSpan(first, size)));
        // A mandatory secondary decal program would require additional rendering support.
        rom[0x165DDC + 4 * 0x20 + 8] = 1;
        Assert.DoesNotContain(GbaThps3ProRoster.Read(rom), pro => pro.Index == 2);
        Assert.Contains(GbaThps3ProRoster.Read(rom), pro => pro.Index == 3);

        "AT6E"u8.CopyTo(rom.AsSpan(0xAC));
        Assert.Empty(GbaThps3ProRoster.Read(rom));
        Assert.Null(GbaThps3ProRoster.ReadDisplayName(stream, rom.AsSpan(first + 3 * size, size)));
    }
}
