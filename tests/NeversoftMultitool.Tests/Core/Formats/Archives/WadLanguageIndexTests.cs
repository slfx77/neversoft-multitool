using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class WadLanguageIndexTests(TestPaths paths, ITestOutputHelper output)
{
    private const string PgBuild = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";

    private static readonly (string Name, int Count, string Hash)[] PgIndexes =
    [
        ("streamsne.hed", 1365, "D15723F254DD7637EE0E89E805890F395A240632F67EEBF9AC7C31F6DF6E4472"),
        ("streamsnf.hed", 1352, "89C50B71EFE202C1C6C1B621C49CF17F0C49CCC27698001D7395AD5890A398BC"),
        ("streamsng.hed", 1352, "E12A6519289FCF3680DE65771753B7FF717853682F87AED2DE58B22E0073F4B4"),
        ("streamsni.hed", 1365, "D15723F254DD7637EE0E89E805890F395A240632F67EEBF9AC7C31F6DF6E4472"),
        ("streamsns.hed", 1357, "AA5A347102DED6D4217C10B7E7300451CF6B3EBCC1ED044A5574D03226A0E27C")
    ];

    [Theory]
    [InlineData("streamsne.hed")]
    [InlineData("streamsnf.hed")]
    [InlineData("streamsng.hed")]
    [InlineData("streamsni.hed")]
    [InlineData("streamsns.hed")]
    public void OneAvailableLanguageIndex_IsEnoughAndUsesExplicitSectorOffsets(string indexName)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var index = scratch.Write(indexName,
            WadLanguageIndexFixture.BuildIndex((@"\streams\fx\sound", 3, 1)));

        Assert.Equal([index], WadArchive.GetHedPaths(wad, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(WadArchive.HasCompanionIndex(wad));
        var entry = Assert.Single(WadArchive.GetFileList(wad, cancellationToken: TestContext.Current.CancellationToken));

        // A one-entry table cannot support the legacy consecutive-overlap heuristic.
        Assert.Equal(3 * 2048L, entry.Offset);
        Assert.Equal(1, entry.Size);
        Assert.Equal("streams/fx/sound", entry.FullName);
        Assert.Equal("sound", entry.Name);
        Assert.Equal("streams/fx", entry.Directory);
        Assert.False(entry.IsCompressed);
        Assert.Equal([indexName], entry.WadIndexNames);
    }

    [Fact]
    public void LanguageUnion_PreservesNamesRangesAndOrderedActualIndexProvenance()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad("StReAmSn.WaD");
        // Deliberately write files in reverse language order and mixed case.
        var spanish = scratch.Write("StReAmSnS.HeD", WadLanguageIndexFixture.BuildIndex(
            ("streams/fx/common", 0, 104), ("streams/vo/es/hello", 4, 120)));
        var italian = scratch.Write("streamsni.hed", WadLanguageIndexFixture.BuildIndex(
            (@"\streams\fx\common", 0, 104), (@"\streams\vo\en\hello", 1, 112)));
        var german = scratch.Write("STREAMSNG.HED", WadLanguageIndexFixture.BuildIndex(
            ("streams/fx/common", 0, 104), ("streams/vo/de/hello", 3, 116)));
        var french = scratch.Write("streamsnf.hed", WadLanguageIndexFixture.BuildIndex(
            ("streams/fx/common", 0, 104), ("streams/vo/fr/hello", 2, 114)));
        var english = scratch.Write("Streamsne.Hed", WadLanguageIndexFixture.BuildIndex(
            (@"\streams\fx\common", 0, 104), (@"\streams\vo\en\hello", 1, 112)));
        var expectedIndexes = new[] { english, french, german, italian, spanish };

        Assert.Equal(expectedIndexes, WadArchive.GetHedPaths(wad, cancellationToken: TestContext.Current.CancellationToken));
        var entries = WadArchive.GetFileList(wad, TestContext.Current.CancellationToken);
        Assert.Equal(5, entries.Count);
        Assert.Equal(10, entries.Sum(static entry => entry.WadIndexNames.Count));
        var byName = entries.ToDictionary(static entry => entry.FullName, StringComparer.Ordinal);
        Assert.Equal(expectedIndexes.Select(Path.GetFileName), byName["streams/fx/common"].WadIndexNames);
        Assert.Equal([Path.GetFileName(english), Path.GetFileName(italian)],
            byName["streams/vo/en/hello"].WadIndexNames);
        Assert.Equal(2048, byName["streams/vo/en/hello"].Offset);
        Assert.Equal(4096, byName["streams/vo/fr/hello"].Offset);
        Assert.Equal(6144, byName["streams/vo/de/hello"].Offset);
        Assert.Equal(8192, byName["streams/vo/es/hello"].Offset);
        Assert.All(entries, entry => Assert.StartsWith("streams/", entry.FullName, StringComparison.Ordinal));
        Assert.Equal(entries.Select(static entry => (entry.FullName, entry.Offset, entry.Size)),
            WadArchive.GetFileList(wad, TestContext.Current.CancellationToken).Select(static entry => (entry.FullName, entry.Offset, entry.Size)));
        var stems = AudioOutputStemPlanner.Plan(entries.Select(static entry =>
            new AudioOutputStemInput(entry.Name, entry.FullName)).ToArray());
        Assert.Equal(entries.Count, stems.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void SameStemIndex_TakesPrecedenceAndKeepsLegacyPs1Grammar()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/language", 1, 104)));
        var sameStem = scratch.Write("StReAmSn.HeD", BuildPs1Index("legacy.bin", 7, 1));

        Assert.Equal([sameStem], WadArchive.GetHedPaths(wad, cancellationToken: TestContext.Current.CancellationToken));
        var entry = Assert.Single(WadArchive.GetFileList(wad, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("legacy.bin", entry.FullName);
        Assert.Equal(7, entry.Offset);
        Assert.Equal(1, entry.Size);
    }

    [Fact]
    public void MalformedSameStemIndex_IsTerminalAndDoesNotFallBackToValidLanguageIndex()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var sameStem = scratch.Write("streamsn.HED", []);
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/valid", 1, 104)));

        Assert.Equal([sameStem], WadArchive.GetHedPaths(wad, cancellationToken: TestContext.Current.CancellationToken));
        AssertRejected(Record.Exception(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData("streamsnx.wad")]
    [InlineData("streams.wad")]
    [InlineData("other.wad")]
    public void OtherWadNames_DoNotBorrowTheStreamsnLanguageIndexes(string wadName)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad(wadName);
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/sound", 0, 104)));

        Assert.False(WadArchive.HasCompanionIndex(wad));
        Assert.Throws<FileNotFoundException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Discovery_DoesNotSearchOtherSuffixesSubdirectoriesOrParentDirectories()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var parentIndex = scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/sound", 0, 104)));
        var child = Path.Combine(scratch.Path, "child");
        Directory.CreateDirectory(child);
        var wad = Path.Combine(child, "streamsn.wad");
        File.WriteAllBytes(wad, new byte[8192]);
        File.WriteAllBytes(Path.Combine(child, "streamsnz.hed"), File.ReadAllBytes(parentIndex));
        var grandchild = Path.Combine(child, "remote");
        Directory.CreateDirectory(grandchild);
        File.WriteAllBytes(Path.Combine(grandchild, "streamsnf.hed"), File.ReadAllBytes(parentIndex));

        Assert.False(WadArchive.HasCompanionIndex(wad));
        Assert.Throws<FileNotFoundException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaseAmbiguousSameDirectoryCompanions_AreRejectedInsteadOfChoosingFirst(bool sameStem)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Distinct case-only files require a case-sensitive directory.");
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var lowerName = sameStem ? "streamsn.hed" : "streamsne.hed";
        var bytes = WadLanguageIndexFixture.BuildIndex(("streams/sound", 0, 104));
        scratch.Write(lowerName, bytes);
        scratch.Write(lowerName.ToUpperInvariant(), bytes);
        if (sameStem)
        {
            scratch.Write("streamsnf.hed", bytes);
        }

        Assert.SkipWhen(Directory.GetFiles(scratch.Path).Count(path =>
                Path.GetFileName(path).Equals(lowerName, StringComparison.OrdinalIgnoreCase)) != 2,
            "The current test directory has case-insensitive filename identity.");

        Assert.Throws<InvalidDataException>(() => WadArchive.GetHedPaths(wad, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)] // Same normalized name, different range.
    [InlineData(1)] // Same physical range, different normalized name.
    [InlineData(2)] // Distinct starts with partial overlap.
    [InlineData(3)] // Same start with different lengths.
    public void CrossIndexConflicts_FailWithoutReturningAPartialUnion(int variant)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(
            ("streams/first", 0, 104), ("streams/conflict", 1, 4096)));
        var conflicting = variant switch
        {
            0 => ("streams/conflict", 4u, 104u),
            1 => ("streams/different", 1u, 4096u),
            2 => ("streams/different", 2u, 104u),
            _ => ("streams/different", 1u, 2048u)
        };
        scratch.Write("streamsnf.hed", WadLanguageIndexFixture.BuildIndex(conflicting));

        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)] // Exact duplicate rows are invalid within one index.
    [InlineData(1)] // Normalized-name duplicate with different range.
    [InlineData(2)] // Range duplicate with different name.
    [InlineData(3)] // Partial overlap.
    public void WithinIndexDuplicatesAndOverlap_AreRejected(int variant)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var second = variant switch
        {
            0 => (@"\streams\first", 1u, 4096u),
            1 => (@"\streams\first", 4u, 104u),
            2 => ("streams/other", 1u, 4096u),
            _ => ("streams/other", 2u, 104u)
        };
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/first", 1, 4096), second));

        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AdjacentAndGappedPositiveRanges_AreAcceptedWithoutInventingAlignmentForLength()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad(length: 8193);
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(
            ("streams/first", 0, 2048), ("streams/adjacent", 1, 1), ("streams/final", 4, 1)));

        var entries = WadArchive.GetFileList(wad, TestContext.Current.CancellationToken);

        Assert.Equal(3, entries.Count);
        Assert.Contains(entries,
            static entry => entry.FullName == "streams/final" && entry.Offset + entry.Size == 8193);
    }

    [Theory]
    [InlineData("streams/../escape")]
    [InlineData("streams/./sound")]
    [InlineData("streams//sound")]
    [InlineData("streams/folder/")]
    [InlineData("other/sound")]
    [InlineData("streams/sound.dsp")]
    [InlineData("streams/sound:alternate")]
    [InlineData("streams/sound*wildcard")]
    [InlineData("streams/sound?wildcard")]
    [InlineData("streams/name\"quoted")]
    [InlineData("streams/name<less")]
    [InlineData("streams/name>more")]
    [InlineData("streams/name|pipe")]
    [InlineData("C:/streams/sound")]
    [InlineData("\\\\streams\\sound")]
    [InlineData("streams/CON")]
    [InlineData("streams/com1/sound")]
    [InlineData("streams/folder./sound")]
    [InlineData("streams/folder /sound")]
    [InlineData("")]
    public void UnsafeForeignOrSuffixedNames_AreRejected(string name)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex((name, 0, 104)));

        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EveryTruncatedPrefixAndExtraTerminalByte_IsRejected()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var complete = WadLanguageIndexFixture.BuildIndex(("streams/one", 0, 104), ("streams/two", 1, 120));
        var index = Path.Combine(scratch.Path, "streamsne.hed");
        for (var length = 0; length < complete.Length; length++)
        {
            File.WriteAllBytes(index, complete[..length]);
            AssertRejected(Record.Exception(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken)));
        }

        File.WriteAllBytes(index, [.. complete, 0]);
        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
        File.WriteAllBytes(index, complete);
        Assert.Equal(2, WadArchive.GetFileList(wad, TestContext.Current.CancellationToken).Count);
    }

    [Theory]
    [InlineData(0)] // NO_WAD flag.
    [InlineData(1)] // Foreign disc-region bits.
    [InlineData(2)] // Zero extent.
    [InlineData(3)] // Out-of-carrier extent.
    [InlineData(4)] // Non-ASCII name byte.
    [InlineData(5)] // Nonzero name alignment.
    [InlineData(6)] // Unterminated name.
    [InlineData(7)] // Empty authored table.
    public void StrictAlternativeHeaderRejectsUnsupportedFlagsFramingAndRanges(int variant)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        var index = WadLanguageIndexFixture.BuildIndex(("streams/a", 0, 104));
        switch (variant)
        {
            case 0: BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4), 0x80000068); break;
            case 1: BinaryPrimitives.WriteUInt32LittleEndian(index, 0x01000000); break;
            case 2: BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4), 0); break;
            case 3: BinaryPrimitives.WriteUInt32LittleEndian(index, 8); break;
            case 4: index[8] = 0x80; break;
            case 5: index[19] = 1; break; // 8-byte fields +10-byte rooted name +NUL =>1 pad byte.
            case 6: index.AsSpan(8).Fill((byte)'a'); break;
            default: index = [0xFF, 0xFF, 0xFF, 0xFF]; break;
        }

        scratch.Write("streamsne.hed", index);

        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MalformedLaterLanguageIndex_DoesNotSilentlyPublishEarlierValidEntries()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad();
        scratch.Write("streamsne.hed", WadLanguageIndexFixture.BuildIndex(("streams/one", 0, 104)));
        scratch.Write("streamsns.hed", WadLanguageIndexFixture.BuildIndex(("streams/two", 1, 104))[..^1]);

        Assert.Throws<InvalidDataException>(() => WadArchive.GetFileList(wad, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void PreCanceledList_PrecedesMissingPathOrIndexIo()
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WadArchive.GetFileList(Path.Combine(scratch.Path, "missing.wad"), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.ThrowsAny<OperationCanceledException>(() => WadArchive.GetFileList(null!, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WadArchive.GetHedPaths(null!, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WadArchive.GetHedPaths(
            Path.Combine(scratch.Path, "missing.wad"), cancellation.Token));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
    }

    [Theory]
    [InlineData(0)] // One-character PS1 name.
    [InlineData(1)] // Hashed entry with ASCII-like low byte, not a filename.
    [InlineData(2)] // Ordinary THUG byte offsets.
    [InlineData(3)] // Legacy THAW sector offsets retain region-bit handling.
    public void SameStemLegacyProfiles_KeepTheirExistingInterpretations(int variant)
    {
        using var scratch = new WadLanguageIndexTestDirectory();
        var wad = scratch.CreateWad("legacy.wad");
        byte[] index;
        if (variant == 0)
        {
            index = BuildPs1Index("a", 1, 1);
        }
        else if (variant == 1)
        {
            index = new byte[24];
            BinaryPrimitives.WriteUInt32LittleEndian(index, 0x61);
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(8), 1);
        }
        else if (variant == 2)
        {
            index = WadLanguageIndexFixture.BuildIndex(("ordinary/one.bin", 0, 1), ("ordinary/two.bin", 10, 1));
        }
        else
        {
            index = WadLanguageIndexFixture.BuildIndex(("ordinary/one.bin", 0x01000001, 2048),
                ("ordinary/two.bin", 0x01000002, 2048));
        }

        scratch.Write("LEGACY.hed", index);

        var entries = WadArchive.GetFileList(wad, TestContext.Current.CancellationToken);

        Assert.Equal(variant < 2 ? 1 : 2, entries.Count);
        if (variant == 0)
        {
            Assert.Equal("a", entries[0].Name);
        }

        if (variant == 1)
        {
            Assert.Equal(0x61u, entries[0].Crc);
        }

        if (variant < 2)
        {
            Assert.Equal(1, entries[0].Offset);
        }

        if (variant == 2)
        {
            Assert.Equal([0, 10], entries.Select(static entry => entry.Offset));
        }

        if (variant == 3)
        {
            Assert.Equal([2048, 4096], entries.Select(static entry => entry.Offset));
        }
    }

    [CorpusFact]
    public void ProvingGround_AllFiveExactIndexesMergeTo4706IndependentlyMatchedNamesAndRanges()
    {
        var wad = RealWadPath();
        var directory = Path.GetDirectoryName(wad)!;
        var expectedPaths = PgIndexes.Select(index => Path.Combine(directory, index.Name)).ToArray();
        Assert.Equal(151_207_936, new FileInfo(wad).Length);
        var expected = new Dictionary<string, ReferenceEntry>(StringComparer.Ordinal);
        var referenceLines = new List<string>();
        var rawCount = 0;
        foreach (var index in PgIndexes)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var bytes = File.ReadAllBytes(Path.Combine(directory, index.Name));
            Assert.Equal(index.Hash, Hash(bytes));
            var rows = ReadReference(bytes, new FileInfo(wad).Length);
            Assert.Equal(index.Count, rows.Count);
            Assert.Equal(rows.Count, rows.Select(static row => row.Name).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(rows.Count, rows.Select(static row => (row.Offset, row.Length)).Distinct().Count());
            rawCount += rows.Count;
            foreach (var row in rows)
            {
                referenceLines.Add(
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{index.Name}\t{row.Name}\t{row.Offset}\t{row.Length}"));
                if (expected.TryGetValue(row.Name, out var prior))
                {
                    Assert.Equal((prior.Offset, prior.Length), (row.Offset, row.Length));
                    prior.Indexes.Add(index.Name);
                }
                else
                {
                    expected.Add(row.Name, new ReferenceEntry(row.Name, row.Offset, row.Length, [index.Name]));
                }
            }
        }

        Assert.Equal(6791, rawCount);
        Assert.Equal(4706, expected.Count);
        Assert.Equal(4706, expected.Values.Select(static entry => (entry.Offset, entry.Length)).Distinct().Count());
        Assert.Equal(146_342_208, expected.Values.Sum(static entry => entry.Length));
        var referenceBytes = Encoding.UTF8.GetBytes(string.Join('\n', referenceLines.Order(StringComparer.Ordinal)));
        Assert.Equal(626072, referenceBytes.Length);
        Assert.Equal("7D7175E6B29B50D1160528B436F57F7D2927399D7109AD2374483F93FF6859A7", Hash(referenceBytes));
        var expectedUnionBytes = Encoding.UTF8.GetBytes(string.Join('\n', expected.Values
            .OrderBy(static entry => entry.Name, StringComparer.Ordinal)
            .Select(static entry => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{entry.Name}\t{entry.Offset}\t{entry.Length}\t{string.Join(',', entry.Indexes.Order(StringComparer.Ordinal))}"))));
        Assert.Equal(476163, expectedUnionBytes.Length);
        Assert.Equal("E25DD3F3E75120CD1C7FC0D9084F1B87D59312CD2249F30D36D94E4B0D24AE0D", Hash(expectedUnionBytes));
        Assert.Equal(expectedPaths, WadArchive.GetHedPaths(wad));

        var actual = WadArchive.GetFileList(wad, TestContext.Current.CancellationToken);

        Assert.Equal(4706, actual.Count);
        Assert.Equal(6791, actual.Sum(static entry => entry.WadIndexNames.Count));
        // The GUI's shared batch planner consumes the full native path, not just
        // the 1,365 repeated basenames. Prove no localized WAV target is lost.
        Assert.Equal(1365,
            actual.Select(static entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var stems = AudioOutputStemPlanner.Plan(actual.Select(static entry =>
            new AudioOutputStemInput(entry.Name, entry.FullName)).ToArray());
        Assert.Equal(4706, stems.Count);
        Assert.Equal(4706, stems.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var remaining = new Dictionary<string, ReferenceEntry>(expected, StringComparer.Ordinal);
        foreach (var entry in actual)
        {
            Assert.True(remaining.Remove(entry.FullName, out var reference),
                "Unknown or duplicate native name: " + entry.FullName);
            Assert.NotNull(reference);
            Assert.Equal(reference.Offset, entry.Offset);
            Assert.Equal(reference.Length, entry.Size);
            Assert.Equal(reference.Indexes, entry.WadIndexNames);
            Assert.False(entry.IsCompressed);
        }

        Assert.Empty(remaining);
        var actualUnionBytes = Encoding.UTF8.GetBytes(string.Join('\n', actual
            .OrderBy(static entry => entry.FullName, StringComparer.Ordinal)
            .Select(static entry => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{entry.FullName}\t{entry.Offset}\t{entry.Size}\t{string.Join(',', entry.WadIndexNames.Order(StringComparer.Ordinal))}"))));
        Assert.Equal(expectedUnionBytes, actualUnionBytes);
        var actualReferenceBytes = Encoding.UTF8.GetBytes(string.Join('\n', actual
            .SelectMany(static entry => entry.WadIndexNames.Select(index => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{index}\t{entry.FullName}\t{entry.Offset}\t{entry.Size}")))
            .Order(StringComparer.Ordinal)));
        Assert.Equal(referenceBytes, actualReferenceBytes);
        output.WriteLine("PG index discovery:5 exact HEDs,6791 authored rows,4706 normalized names/physical ranges," +
                         "146342208 payload bytes; all name/range/provenance fields independently matched. No full PCM decode in this gate.");
    }

    [Theory]
    [InlineData("streams/animals/growl", 139, 3776, 6440,
        "86BD29F4E21709ABFDE9FA8D39AD6C68B81B84F768F84673E6C09AA1AAF60B18",
        "6F0652E09C4D3667D166F5ED24338F67CF9134385707A82BAE368C1E2D9DA431")]
    [InlineData("streams/ambiences/pigeons_cooing", 70, 139552, 244048,
        "6C3D14C1E193E5D4CD0BF9C1E78E679DEAAF2C547FEA6260FCA96714113775AA",
        "CA61CC33CF23221E9E72B5A5D6E6C70AB184857DE04B2204A65859DF251E82A1")]
    public void ProvingGround_FixedDiscoveredEntriesMatchIndependentSourceAndOnePassPcmPins(
        string name, int sector, int length, int sampleCount, string sourceHash, string pcmHash)
    {
        // Two bounded real ranges only; the separate explicit corpus test covers
        // complete discovery. PCM pins predate this automatic-discovery route.
        var wad = RealWadPath();
        var backend = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var entry = Assert.Single(backend.Entries, entry => entry.FullName == name);
        Assert.Equal(sector * 2048L, entry.Offset);
        Assert.Equal(length, entry.Size);
        Assert.Contains("streamsne.hed", entry.WadIndexNames);
        var source = new ArchiveAssetSource(backend, entry);

        var encoded = source.ReadBytes();
        Assert.Equal(sourceHash, Hash(encoded));
        var samples = WiiDspAudio.Decode(encoded, TestContext.Current.CancellationToken);
        Assert.Equal(sampleCount, samples.Length);
        var pcm = new byte[samples.Length * 2];
        for (var index = 0; index < samples.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * 2), samples[index]);
        }

        Assert.Equal(pcmHash, Hash(pcm));
        Assert.Equal(sourceHash, Hash(source.ReadBytes()));
    }

    private string RealWadPath()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds not available");
        var build = Path.Combine(paths.SampleBuildsDir!, PgBuild);
        Assert.SkipWhen(!Directory.Exists(build), "Fixed Proving Ground Wii build not available");
        var wad = Path.Combine(build, "streams", "streamsn.wad");
        Assert.True(File.Exists(wad), "Missing exact Proving Ground Wii streamsn.wad");
        return wad;
    }

    private static List<(string Name, long Offset, int Length)> ReadReference(byte[] bytes, long wadLength)
    {
        // Independent fixed-corpus reader. It does not call any WAD/HED parser,
        // discovery helper, sector heuristic, or production merge implementation.
        var result = new List<(string, long, int)>();
        var position = 0;
        var ended = false;
        while (position + 4 <= bytes.Length)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var sector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position));
            position += 4;
            if (sector == uint.MaxValue)
            {
                ended = true;
                break;
            }

            Assert.Equal(0u, sector & 0xFF000000);
            Assert.True(position + 4 <= bytes.Length);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position));
            position += 4;
            Assert.InRange(size, 1u, (uint)int.MaxValue);
            var start = position;
            while (position < bytes.Length && bytes[position] != 0)
            {
                Assert.InRange(bytes[position], (byte)0x20, (byte)0x7E);
                position++;
            }

            Assert.True(position < bytes.Length && position > start);
            var rawName = Encoding.ASCII.GetString(bytes, start, position - start);
            var name = rawName.Replace('\\', '/').TrimStart('/');
            Assert.StartsWith("streams/", name, StringComparison.Ordinal);
            Assert.Equal(name.ToLowerInvariant(), name);
            Assert.Equal("", Path.GetExtension(name));
            Assert.DoesNotContain(name.Split('/'), static component => component is "" or "." or "..");
            position++;
            while ((position & 3) != 0)
            {
                Assert.True(position < bytes.Length);
                Assert.Equal((byte)0, bytes[position++]);
            }

            var offset = sector * 2048L;
            Assert.InRange(offset, 0, wadLength - size);
            result.Add((name, offset, checked((int)size)));
        }

        Assert.True(ended);
        Assert.Equal(bytes.Length, position);
        return result;
    }

    private static byte[] BuildPs1Index(string name, uint offset, uint length)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
        while ((stream.Position & 3) != 0)
        {
            writer.Write((byte)0);
        }

        writer.Write(offset);
        writer.Write(length);
        writer.Write((byte)0xFF);
        return stream.ToArray();
    }

    private static void AssertRejected(Exception? error)
    {
        Assert.NotNull(error);
        Assert.True(error is InvalidDataException or EndOfStreamException or FileNotFoundException, error.ToString());
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private sealed record ReferenceEntry(string Name, long Offset, int Length, List<string> Indexes);
}

internal static class WadLanguageIndexFixture
{
    // Test callers may provide a normalized logical name. Author it with the
    // source's leading separator; explicitly rooted malformed names are kept verbatim.
    internal static byte[] BuildIndex(params (string Name, uint Sector, uint Length)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        foreach (var entry in entries)
        {
            writer.Write(entry.Sector);
            writer.Write(entry.Length);
            var authoredName = entry.Name.StartsWith('/') || entry.Name.StartsWith('\\')
                ? entry.Name
                : "\\" + entry.Name;
            writer.Write(Encoding.ASCII.GetBytes(authoredName));
            writer.Write((byte)0);
            while ((stream.Position & 3) != 0)
            {
                writer.Write((byte)0);
            }
        }

        writer.Write(uint.MaxValue);
        return stream.ToArray();
    }
}

internal sealed class WadLanguageIndexTestDirectory : IDisposable
{
    private const string Prefix = "wad-language-index-";
    private readonly string _outputRoot;

    public WadLanguageIndexTestDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                continue;
            }

            _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
            Path = System.IO.Path.Combine(_outputRoot, Prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            return;
        }

        throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
    }

    public string Path { get; }

    public void Dispose()
    {
        var target = System.IO.Path.GetFullPath(Path);
        Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
        Assert.StartsWith(Prefix, System.IO.Path.GetFileName(target));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }
    }

    public string Write(string name, byte[] bytes)
    {
        var destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        Assert.Equal(Path, System.IO.Path.GetDirectoryName(destination));
        File.WriteAllBytes(destination, bytes);
        return destination;
    }

    public string CreateWad(string name = "streamsn.wad", int length = 16384)
    {
        return Write(name, new byte[length]);
    }
}