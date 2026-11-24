using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaS3DProRosterTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk", 0xC7, 7, 212, -1)]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Elissa Steamer", 0x200C7, 7, 214, 17)]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Rune Glifberg", 0x800C7, 7, 216, 19)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "Tony Hawk", 0xC7, 31, 279, -1)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "Mike Vallely", 0xCD, 31, 238, -1)]
    [InlineData("Tony Hawk's American Sk8land (2005-10, GBA - Final)", "Tony Hawk", 0xCD, 31, 212, -1)]
    [InlineData("Tony Hawk's American Sk8land (2005-10, GBA - Final)", "Mindy", 0x200CD, 31, 214, 17)]
    public void NamedProUsesThePlayerPartsAndSelectedOutfitFaceGroups(string build, string name, int groupMask,
        int partMask, int expectedFaces, int extraHeadGroup)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        Assert.SkipWhen(path is null, "GBA cartridge unavailable");
        var rom = File.ReadAllBytes(path);
        var pro = Assert.Single(GbaS3DProRoster.Read(rom), skater => skater.Name == name);
        var model = GbaS3DModel.TryReadAt(rom, pro.ModelOffset);
        Assert.NotNull(model);
        Assert.Equal((uint)groupMask, pro.FaceGroupMask);
        Assert.Equal((byte)partMask, pro.PartMask);
        var all = GbaS3DModel.ReadFaces(model);
        var visible = all.Where(pro.DrawsFace).ToArray();
        Assert.Equal(expectedFaces, visible.Length);
        var headPart = model.Parts.Count == 7 ? 0 : 1;
        var headGroups = visible.Where(f => f.Part == headPart).Select(f => (int)f.Group).Distinct().Order();
        Assert.Equal(extraHeadGroup < 0 ? new[] { 0 } : new[] { 0, extraHeadGroup }, headGroups);
        if (model.Parts.Count == 7 && name == "Mike Vallely")
        {
            // His group mask enables group 3, but its cart geometry is in disabled part 5.
            Assert.Contains(all, f => f.Part == 5 && f.Group == 3);
            Assert.DoesNotContain(visible, f => f.Part == 5);
        }
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", 0x4A53C4,
        "Tony Hawk|Bob Burnquist|Steve Caballero|Kareem Campbell|Rune Glifberg|Eric Koston|Bucky Lasek|" +
        "Bam Margera|Rodney Mullen|Chad Muska|Andrew Reynolds|Geoff Rowley|Elissa Steamer|Jamie Thomas|" +
        "Paul Rodriguez|Arto Saari|Mike Vallely")]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 0x47A0BC,
        "Tony Hawk|Bob Burnquist|Eric Koston|Bam Margera|Rodney Mullen|Chad Muska|" +
        "Eric Sparrow|Mike Vallely|Big Foot|Wee-Bones")]
    [InlineData("Tony Hawk's American Sk8land (2005-10, GBA - Final)", 0x4135E4,
        "Tony Hawk|Mindy|Paul Rodriguez|Daewon Song|Mike Vallely|Rodney Mullen|Andrew Reynolds|Tony Alva")]
    public void CarvesExactRosterAndResolvesTheOriginalRecords(string build, int riderOffset, string names)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        Assert.SkipWhen(path == null, "GBA cartridge unavailable");
        var rom = File.ReadAllBytes(path);
        var expected = names.Split('|');
        var pros = GbaS3DProRoster.Read(rom);
        Assert.Equal(expected, pros.Select(pro => pro.Name));
        Assert.Equal(Enumerable.Range(0, expected.Length), pros.Select(pro => pro.Index));

        var carved = GbaLevelCarver.Carve(rom)
            .Where(entry => entry.Path.EndsWith(".chr.gba", StringComparison.Ordinal) &&
                            entry.Data.Length == GbaS3DProRoster.RecordSize)
            .ToArray();
        Assert.Equal(pros.Count, carved.Length);
        foreach (var pro in pros)
        {
            var entry = carved[pro.Index];
            var slug = pro.Name.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            Assert.Equal($"models/{pro.Index:D2}_{slug}.chr.gba", entry.Path);
            Assert.True(entry.Data.AsSpan().SequenceEqual(rom.AsSpan(pro.RecordOffset, GbaS3DProRoster.RecordSize)));
            Assert.Equal(riderOffset, pro.ModelOffset);
            Assert.Equal(pro, GbaS3DProRoster.TryResolve(rom, entry.Data));
        }

        // Identical records at different slots can select different clothes. The
        // extracted bytes alone could not distinguish them after this corruption.
        carved[0].Data.CopyTo(rom, pros[1].RecordOffset);
        Assert.Null(GbaS3DProRoster.TryResolve(rom, carved[0].Data));
        Assert.Null(GbaS3DProRoster.TryResolve(rom, carved[1].Data));
    }
}
