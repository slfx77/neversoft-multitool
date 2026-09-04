using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the cartridge's trick-gap table and its join to the level entity
///     records — the engine's own join, taken from the walk at <c>0x08014304</c>
///     and the gap constructor at <c>0x0801033C</c>.
/// </summary>
public sealed class GbaGapTableTests(TestPaths paths)
{
    private const string Thps2Build = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";
    private const string Thps2Rom = "Tony Hawk's Pro Skater 2 (USA, Europe).gba";

    private byte[]? Load(string build, string file)
    {
        var path = paths.FindSampleFile(build, file);
        return path == null ? null : File.ReadAllBytes(path);
    }

    [CorpusFact]
    public void TheTableIsFoundByShapeAndReadsExactly()
    {
        var rom = Load(Thps2Build, Thps2Rom);
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var table = GbaGapTable.Find(rom!);
        Assert.Equal(215, table.Count);
        Assert.Equal(0x0075105C, table[0].Offset);

        var categories = table.Where(g => g.IsCategory).ToList();
        var gaps = table.Where(g => !g.IsCategory).ToList();
        Assert.Equal(41, categories.Count);
        Assert.Equal(174, gaps.Count);

        // Six category names, repeated once per level's band.
        Assert.Equal(
            ["AIR GAPS", "GRIND GAPS", "LINES", "LIP GAPS", "MANUAL GAPS", "OTHER GAPS"],
            categories.Select(c => c.Name).Distinct().Order());

        Assert.Equal(0, gaps.Min(g => g.Id));
        Assert.Equal(7400, gaps.Max(g => g.Id));
        Assert.Equal(gaps.Count, gaps.Select(g => g.Id).Distinct().Count());
        Assert.All(gaps, g => Assert.True(g.Score > 0, $"{g.Name} should carry a score"));
        Assert.Equal("[WINGTIP HANGTIME]", GbaGapTable.ByIdOf(table)[4].Name);
    }

    /// <summary>
    ///     Every gap record in every level resolves to a name, with nothing left
    ///     over. That exhaustiveness is what makes the join a result rather than a
    ///     plausible mapping.
    /// </summary>
    [CorpusFact]
    public void EveryGapEntityResolvesToANamedGap()
    {
        var rom = Load(Thps2Build, Thps2Rom);
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var byId = GbaGapTable.ByIdOf(GbaGapTable.Find(rom!));
        var categories = GbaGapTable.CategoriesOf(GbaGapTable.Find(rom!));
        var all = GbaLevelEntityTable.FindLevelRecordOffsets(rom!)
            .Select(offset => GbaLevelEntityTable.TryRead(rom!, offset))
            .Where(list => list != null)
            .SelectMany(list => list!)
            .ToList();

        Assert.Equal(510, all.Count);
        var gapRecords = all.Where(e => e.IsGap).ToList();
        Assert.Equal(388, gapRecords.Count);
        Assert.Equal(122, all.Count - gapRecords.Count);
        Assert.All(gapRecords, e => Assert.True(
            byId.ContainsKey(e.GapId), $"gap id {e.GapId} should be named"));
        Assert.Equal(173, gapRecords.Select(e => e.GapId).Distinct().Count());

        // Two different censuses, easy to conflate: how many RECORDS fall in each
        // category, and how many distinct NAMED gaps each category holds.
        var recordCensus = gapRecords
            .GroupBy(e => categories[e.GapId])
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["AIR GAPS"] = 158,
                ["GRIND GAPS"] = 143,
                ["MANUAL GAPS"] = 28,
                ["LIP GAPS"] = 22,
                ["LINES"] = 21,
                ["OTHER GAPS"] = 16
            }.OrderBy(kv => kv.Key),
            recordCensus.OrderBy(kv => kv.Key));

        var nameCensus = GbaGapTable.Find(rom!)
            .Where(g => !g.IsCategory)
            .GroupBy(g => categories[g.Id])
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["AIR GAPS"] = 60,
                ["GRIND GAPS"] = 65,
                ["MANUAL GAPS"] = 11,
                ["LIP GAPS"] = 21,
                ["LINES"] = 10,
                ["OTHER GAPS"] = 7
            }.OrderBy(kv => kv.Key),
            nameCensus.OrderBy(kv => kv.Key));
    }

    /// <summary>
    ///     The last four bytes are one word, and its sign is what the engine
    ///     dispatches on. Bit 30 is NOT part of the id: a gap's records appear under
    ///     both the <c>0x8…</c> and <c>0xC…</c> spellings of the same id, which is
    ///     what the constructor's <c>0x3FFFFFFF</c> mask throws away.
    /// </summary>
    [CorpusFact]
    public void TheTypeWordIsOneFieldAndBitThirtyIsNotPartOfTheId()
    {
        var rom = Load(Thps2Build, Thps2Rom);
        Assert.SkipWhen(rom == null, "THPS2 GBA ROM sample not available");

        var all = GbaLevelEntityTable.FindLevelRecordOffsets(rom!)
            .Select(offset => GbaLevelEntityTable.TryRead(rom!, offset))
            .Where(list => list != null)
            .SelectMany(list => list!)
            .ToList();

        Assert.All(all, e => Assert.Equal(e.Field6 | (e.Field7 << 16), e.Type));
        Assert.All(all, e => Assert.Equal(e.Type < 0, e.IsGap));

        var gaps = all.Where(e => e.IsGap).ToList();
        var bothSpellings = gaps
            .GroupBy(e => e.GapId)
            .Count(g => g.Select(e => ((uint)e.Type >> 30) & 1).Distinct().Count() == 2);
        Assert.Equal(152, bothSpellings);
    }

    /// <summary>
    ///     No other cartridge yields this layout. That is deliberately NOT recorded
    ///     as "the later carts ship no gaps": from THPS3 on, assets go through the
    ///     cartridge's own compression dispatcher, so a plaintext scan cannot see a
    ///     table that is stored compressed — THPS3, THPS4 and THUG have only 7, 1 and
    ///     2 bracketed names in the clear in the whole ROM.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", "Tony Hawk's Pro Skater 3 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "Tony Hawk's Pro Skater 4 (USA, Europe).gba")]
    [InlineData("Tony Hawk's Underground (2003-10-27, GBA - Final)", "Tony Hawk's Underground (USA, Europe).gba")]
    [InlineData("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "Tony Hawk's Underground 2 (USA, Europe).gba")]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "Tony Hawk's American Sk8land (USA).gba")]
    [InlineData("Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)", "Tony Hawk's Downhill Jam (USA).gba")]
    public void OnlyThps2YieldsThisLayout(string build, string file)
    {
        var rom = Load(build, file);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
        Assert.Empty(GbaGapTable.Find(rom!));
    }
}
