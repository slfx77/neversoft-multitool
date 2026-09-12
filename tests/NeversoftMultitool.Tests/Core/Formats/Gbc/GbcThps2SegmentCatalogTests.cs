using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;
using Catalog = NeversoftMultitool.Core.Formats.Gbc.GbcThps2SegmentCatalog;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2SegmentCatalogTests(TestPaths paths)
{
    [Fact]
    public void All100BindingsAnd92OwnersRetainTypedRecordsAndEightExactAliases()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var root = golden.RootElement;
        Assert.Equal(Catalog.SupportedSha256, root.GetProperty("romSha256").GetString());
        Assert.Equal([0, 2, 4, 6], catalog.Levels.Select(value => value.GlobalLevel));
        Assert.Equal(100, catalog.Families.Sum(value => value.Bindings.Count));
        Assert.Equal(92, catalog.CountedLists.Count);
        Assert.Equal(1234, catalog.CountedLists.Sum(value => value.Source.Bytes));
        Assert.Equal(258, catalog.CountedLists.Sum(value => value.Count));
        foreach (var level in catalog.Levels)
        {
            Assert.Equal(25, level.Lists.Count);
            Assert.Equal(new byte[] { 1, (byte)level.Selector }, catalog.ReadSource(level.Selection));
            Assert.Equal(0x18BBB + level.GlobalLevel * 2, level.Selection.RomOffset);
        }

        foreach (var family in catalog.Families)
        {
            var reference = root.GetProperty("families").EnumerateArray().Single(value => S(value, "name") == family.Name);
            CheckSource(catalog, rom, reference.GetProperty("root"), family.Root);
            Assert.Equal(I(reference, "slotsPerLevel"), family.SlotsPerLevel);
            Assert.Equal(reference.GetProperty("consumers").EnumerateArray().Select(value => value.GetUInt16()), family.ConsumerEntries);
            foreach (var binding in family.Bindings)
            {
                var expected = reference.GetProperty("lists")[binding.Selector * family.SlotsPerLevel + binding.Slot];
                Assert.Equal(I(expected, "globalLevel"), binding.GlobalLevel);
                Assert.Equal(I(expected, "selector"), binding.Selector);
                Assert.Equal(I(expected, "slot"), binding.Slot);
                Assert.Equal(family.Kind, binding.Family);
                Assert.Contains(binding, catalog.Levels[binding.Selector].Lists);
                CheckSource(catalog, rom, expected.GetProperty("pointer"), binding.Pointer);
                CheckSource(catalog, rom, expected.GetProperty("data"), binding.Data.Source);
                Assert.Equal(I(expected, "count"), binding.Data.Count);
                Assert.Equal(I(expected, "recordBytes"), binding.Data.RecordBytes);
                Assert.Equal(family.RecordBytes, binding.Data.RecordBytes);
                Assert.Equal(new byte[] { (byte)binding.Data.Count }, catalog.ReadSource(binding.Data.CountSource));
                Assert.Equal(binding.Data.Source.RomOffset, binding.Data.CountSource.RomOffset);
                Assert.Equal(1 + binding.Data.Count * binding.Data.RecordBytes, binding.Data.Source.Bytes);
                Assert.Equal(binding.Data.Count, binding.Data.Pairs.Count + binding.Data.Triples.Count);
                foreach (var pair in binding.Data.Pairs)
                {
                    var record = expected.GetProperty("records")[pair.Index];
                    CheckSource(catalog, rom, record.GetProperty("source"), pair.Source);
                    Assert.Equal(record.GetProperty("words").EnumerateArray().Select(value => value.GetUInt16()),
                        new[] { pair.FirstWord, pair.SecondWord });
                }

                foreach (var triple in binding.Data.Triples)
                {
                    var record = expected.GetProperty("records")[triple.Index];
                    CheckSource(catalog, rom, record.GetProperty("source"), triple.Source);
                    Assert.Equal(record.GetProperty("words").EnumerateArray().Select(value => value.GetUInt16()),
                        new[] { triple.FirstWord, triple.SecondWord, triple.ThirdWord });
                }
            }
        }

        var aliases = 0;
        foreach (var group in root.GetProperty("aliasGroups").EnumerateArray())
        {
            var bindings = group.GetProperty("bindings").EnumerateArray().Select(value =>
                catalog.Families.Single(family => family.Name == S(value, "family")).Bindings.Single(binding =>
                    binding.GlobalLevel == I(value, "globalLevel") && binding.Slot == I(value, "slot"))).ToArray();
            Assert.Equal(2, bindings.Length);
            Assert.Same(bindings[0].Data, bindings[1].Data);
            CheckSource(catalog, rom, group.GetProperty("source"), bindings[0].Data.Source);
            aliases++;
        }

        Assert.Equal(8, aliases);
        CheckSource(catalog, rom, root.GetProperty("sourceConsumers"), catalog.Consumer);
        CheckSource(catalog, rom, root.GetProperty("mapper"), catalog.Mapper);
        CheckSource(catalog, rom, root.GetProperty("selectionTable"), catalog.SelectionTable);
    }

    [Fact]
    public void All4892OriginalPredicateCallsPreserveFirstMatchAndNativeZeroSlotDistinction()
    {
        var catalog = Catalog.Load(Rom(), TestContext.Current.CancellationToken);
        using var golden = Golden();
        Assert.Equal(5435, I(golden.RootElement, "originalCallCount"));
        Assert.Equal(2805999, I(golden.RootElement, "originalInstructions"));
        Assert.Equal(0, I(golden.RootElement, "nativeHelperBoundaries"));
        var calls = 0;
        var matchedZeroSlots = 0;
        var unmatched = 0;
        foreach (var row in golden.RootElement.GetProperty("cases").EnumerateArray())
        {
            var entry = I(row, "entry");
            if (entry == 0x3077)
            {
                continue;
            }

            var global = I(row, "globalLevel");
            var x = row.GetProperty("x").GetUInt16();
            var y = row.GetProperty("y").GetUInt16();
            var direction = I(row, "direction") != 0;
            var expected = row.GetProperty("expectedMatch");
            Catalog.Source? source;
            switch (entry)
            {
                case 0x2EDD:
                case 0x2EF9:
                case 0x2F15:
                case 0x2F31:
                    var kind = entry switch
                    {
                        0x2EDD => Catalog.FamilyKind.Interval4728,
                        0x2EF9 => Catalog.FamilyKind.Interval471C,
                        0x2F15 => Catalog.FamilyKind.Interval4710,
                        _ => Catalog.FamilyKind.Interval46C8
                    };
                    var pair = catalog.FindInterval(kind, global, x, TestContext.Current.CancellationToken);
                    source = pair?.Record.Source;
                    if (pair is not null)
                    {
                        Assert.Equal(expected.GetInt32(), pair.Record.Index);
                    }
                    break;
                case 0x2F5E:
                    var classified = catalog.Classify(global, x, TestContext.Current.CancellationToken);
                    source = classified?.Record.Source;
                    if (classified is not null)
                    {
                        Assert.Equal(expected[0].GetInt32(), classified.Binding.Slot);
                        Assert.Equal(expected[1].GetInt32(), classified.Record.Index);
                        Assert.Equal(I(row, "nativeSlotCode"), classified.NativeClassCode);
                    }
                    break;
                case 0x2FE0:
                    var directional = catalog.FindDirectional(global, direction, x, y, TestContext.Current.CancellationToken);
                    source = directional?.Record.Source;
                    if (directional is not null)
                    {
                        Assert.Equal(expected.GetInt32(), directional.Record.Index);
                    }
                    break;
                case 0x30A6:
                case 0x31A2:
                    var slope = entry == 0x30A6
                        ? catalog.FindSlope(global, x, y, TestContext.Current.CancellationToken)
                        : catalog.FindSlopeInterval(global, x, TestContext.Current.CancellationToken);
                    source = slope?.Record.Source;
                    if (slope is not null)
                    {
                        Assert.Equal(expected[0].GetInt32(), slope.Binding.Slot);
                        Assert.Equal(expected[1].GetInt32(), slope.Record.Index);
                        Assert.Equal(I(row, "nativeSlotCode"), slope.NativeSlotCode);
                        if (entry == 0x30A6)
                        {
                            Assert.Equal(expected[2].GetUInt16(), slope.Ordinate);
                        }
                        else
                        {
                            Assert.Null(slope.Ordinate);
                        }
                        matchedZeroSlots += slope.NativeSlotCode == 0 ? 1 : 0;
                    }
                    break;
                case 0x323C:
                    var anchor = catalog.FindAnchor(global, direction, x, TestContext.Current.CancellationToken);
                    source = anchor?.Record.Source;
                    if (anchor is not null)
                    {
                        Assert.Equal(expected[0].GetInt32(), anchor.Record.Index);
                        Assert.Equal(expected[1].GetUInt16(), anchor.Difference);
                    }
                    break;
                default:
                    throw new InvalidDataException("Unexpected original query fixture entry");
            }

            if (expected.ValueKind == JsonValueKind.Null)
            {
                Assert.Null(source);
                unmatched++;
            }
            else
            {
                Assert.NotNull(source);
                var owner = row.GetProperty("source");
                Assert.Equal(I(owner, "bank"), source.Bank);
                Assert.Equal(I(owner, "address"), source.Address);
                Assert.Equal(S(owner, "sha256"), source.Sha256);
            }
            calls++;
        }

        Assert.Equal(4892, calls);
        Assert.True(matchedZeroSlots > 0);
        Assert.True(unmatched > 0);
    }

    [Fact]
    public void All543IndexedRecordsMatchOriginalOutputBytesAndIndependentCallerAnchors()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden = Golden();
        var expected = golden.RootElement.GetProperty("indexedPath");
        var path = catalog.IndexedPath;
        Assert.Equal(4, path.GlobalLevel);
        Assert.Equal(2, path.Selector);
        Assert.Equal(543, path.RecordCount);
        Assert.Equal(5, path.RecordBytes);
        CheckSource(catalog, rom, expected.GetProperty("source"), path.Source);
        CheckSource(catalog, rom, expected.GetProperty("consumer"), path.Consumer);
        CheckSource(catalog, rom, expected.GetProperty("gate"), path.Gate);
        CheckSource(catalog, rom, expected.GetProperty("anchors"), path.Anchors);
        CheckSource(catalog, rom, expected.GetProperty("caller"), path.Caller);
        CheckSource(catalog, rom, expected.GetProperty("exitGate"), path.ExitGate);
        Assert.Equal(0x6E69, path.Source.Address + path.Source.Bytes);
        var calls = golden.RootElement.GetProperty("cases").EnumerateArray().Where(value => I(value, "entry") == 0x3077).ToArray();
        Assert.Equal(543, calls.Length);
        foreach (var row in calls)
        {
            var index = I(row, "inputHL");
            var record = catalog.ReadIndexedPath(index, TestContext.Current.CancellationToken);
            var reference = expected.GetProperty("records")[index];
            Assert.Same(path.Records[index], record);
            Assert.Equal(index, record.Index);
            Assert.Equal(reference.GetProperty("selectorByte").GetByte(), record.SelectorByte);
            Assert.Equal(reference.GetProperty("word0").GetUInt16(), record.FirstWord);
            Assert.Equal(reference.GetProperty("word1").GetUInt16(), record.SecondWord);
            CheckSource(catalog, rom, row.GetProperty("source"), record.Source);
        }

        Assert.Equal(0x63CF, path.Records[0].Source.Address + 1);
        Assert.Equal(0x6E65, path.Records[542].Source.Address + 1);
        Assert.Equal(1696, path.Records[0].FirstWord);
        Assert.Equal(1800, path.Records[542].FirstWord);
    }

    [Fact]
    public void SourcesAliasesAndCollectionsStayImmutableAndInvalidQueriesAreBounded()
    {
        var rom = Rom();
        var catalog = Catalog.Load(rom);
        var owner = catalog.CountedLists.First(value => value.Count > 0);
        var original = catalog.ReadSource(owner.Source);
        var copy = catalog.ReadSource(owner.Source);
        Array.Fill(copy, (byte)0xFF);
        Array.Fill(rom, (byte)0);
        Assert.Equal(original, catalog.ReadSource(owner.Source));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(owner.Source with { Bytes = owner.Source.Bytes + 1 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Level>)catalog.Levels).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.Family>)catalog.Families).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.CountedList>)catalog.CountedLists).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.ListBinding>)catalog.Levels[0].Lists).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.PairRecord>)owner.Pairs).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<Catalog.PathRecord>)catalog.IndexedPath.Records).Clear());
        foreach (var global in new[] { -1, 1, 3, 5, 7 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindInterval(Catalog.FamilyKind.Interval4728, global, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Classify(global, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindDirectional(global, false, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindSlope(global, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindSlopeInterval(global, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindAnchor(global, false, 0));
        }

        foreach (var family in new[] { Catalog.FamilyKind.ClassifiedIntervals, Catalog.FamilyKind.SlopeSegments, (Catalog.FamilyKind)99 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.FindInterval(family, 0, 0));
        }
        foreach (var index in new[] { -1, 543, 0x8000, int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadIndexedPath(index));
        }

        var cancelled = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => Catalog.Load(rom, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.FindInterval(Catalog.FamilyKind.Interval4728, 0, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.Classify(0, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.FindDirectional(0, false, 0, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.FindSlope(0, 0, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.FindSlopeInterval(0, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.FindAnchor(0, false, 0, cancelled));
        Assert.Throws<OperationCanceledException>(() => catalog.ReadIndexedPath(0, cancelled));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(rom));
        Assert.Throws<InvalidDataException>(() => Catalog.Load(new byte[32]));
    }

    private static void CheckSource(Catalog catalog, byte[] rom, JsonElement expected, Catalog.Source source)
    {
        Assert.Equal(I(expected, "bank"), source.Bank);
        Assert.Equal(I(expected, "address"), source.Address);
        Assert.Equal(I(expected, "romOffset"), source.RomOffset);
        Assert.Equal(I(expected, "bytes"), source.Bytes);
        Assert.Equal(S(expected, "sha256"), source.Sha256);
        Assert.Equal(Convert.FromHexString(S(expected, "sourceHex")), catalog.ReadSource(source));
        Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        Assert.Equal(source.Sha256, Convert.ToHexStringLower(SHA256.HashData(catalog.ReadSource(source))));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }
    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2Segments.json")));
    private static int I(JsonElement value, string key) => value.GetProperty(key).GetInt32();
    private static string S(JsonElement value, string key) => value.GetProperty(key).GetString()!;
}
