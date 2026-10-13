using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Checks the shared SDAT grammar, full-source admission and borrowed stream ownership.</summary>
/// <param name="paths">The existing optional private corpus fixture locator.</param>
public sealed class SdatStreamingInputTests(TestPaths paths)
{
    /// <summary>All input routes retain FAT order, exact owner names, payload offsets and magic-derived extensions.</summary>
    [Fact]
    public void ByteStreamAndPhysicalListingsKeepAuthoredMetadataAndOrder()
    {
        byte[][] payloads = ["STRM1"u8.ToArray(), "SWAV2"u8.ToArray(), "SWAR3"u8.ToArray(),
            "SBNK4"u8.ToArray(), "SSEQ5"u8.ToArray(), "SSAR6"u8.ToArray(), [1, 2, 3]];
        var fixture = SdatRetainedFixture.Create(payloads, [(7, 0, "first"), (3, 1, "wave")]);
        // The legacy grammar reads its block table at byte 16 even when this field is larger.
        BinaryPrimitives.WriteUInt16LittleEndian(fixture.Bytes.AsSpan(12), 64);
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "fixture.sdat");
        File.WriteAllBytes(path, fixture.Bytes);
        using var input = new SdatObservedStream(new SdatSparseStream(fixture.Bytes, fixture.Bytes.Length, 7));
        input.Position = 19;
        (string Name, long Offset, long Size)[] expected =
        [
            ("strm/first.strm", 327, 5), ("wave/wave.swav", 332, 5),
            ("file/file_0002.swar", 337, 5), ("file/file_0003.sbnk", 342, 5),
            ("file/file_0004.sseq", 347, 5), ("file/file_0005.ssar", 352, 5),
            ("file/file_0006.bin", 357, 3)
        ];

        Assert.Equal(expected, SdatArchive.BuildFileList(fixture.Bytes).Select(Describe));
        Assert.Equal(expected, SdatArchive.GetFileList(input).Select(Describe));
        Assert.Equal(expected, SdatArchive.GetFileList(path).Select(Describe));
        Assert.Equal(19, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
    }

    /// <summary>The earliest kind and record own a FAT member; null, empty and invalid references retain legacy behavior.</summary>
    [Fact]
    public void FirstOwnerWinsAndNullOrEmptyNamesRemainDistinct()
    {
        var fixture = SdatRetainedFixture.Create(["STRM"u8.ToArray(), "SWAV"u8.ToArray(), "STRM"u8.ToArray()],
            [(7, 0, "late-kind"), (0, 0, "first-seq"), (0, 0, "second-seq"),
                (3, 1, null), (7, 2, ""), (7, 99, "outside")]);
        using var input = new SdatObservedStream(new MemoryStream(fixture.Bytes, false));
        string[] expected = ["seq/first-seq.strm", "wave/wave_0001.swav", "strm/.strm"];

        Assert.Equal(expected, SdatArchive.BuildFileList(fixture.Bytes).Select(entry => entry.FullName));
        Assert.Equal(expected, SdatArchive.GetFileList(input).Select(entry => entry.FullName));
    }

    /// <summary>Missing optional metadata blocks preserve the original kind and ordinal fallbacks.</summary>
    /// <param name="withInfo">Whether a record still owns the member.</param>
    /// <param name="withSymbols">Whether a name block exists.</param>
    /// <param name="expectedName">The unchanged resulting full name.</param>
    [Theory]
    [InlineData(true, false, "strm/strm_0000.strm")]
    [InlineData(false, true, "file/file_0000.strm")]
    [InlineData(false, false, "file/file_0000.strm")]
    public void OptionalBlocksKeepFallbackNames(bool withInfo, bool withSymbols, string expectedName)
    {
        var fixture = SdatRetainedFixture.Create(["STRM"u8.ToArray()], [(7, 0, "named")], withInfo, withSymbols);
        using var input = new SdatObservedStream(new MemoryStream(fixture.Bytes, false));

        Assert.Equal(expectedName, Assert.Single(SdatArchive.BuildFileList(fixture.Bytes)).FullName);
        Assert.Equal(expectedName, Assert.Single(SdatArchive.GetFileList(input)).FullName);
    }

    /// <summary>ASCII replacement and an unterminated name extending to EOF agree across bounded string reads.</summary>
    [Fact]
    public void AsciiAndUnterminatedLongNamesKeepExistingSpelling()
    {
        var fixture = SdatRetainedFixture.Create(["STRM"u8.ToArray()], [(7, 0, "unused")]);
        var nameBytes = new byte[65_539];
        Array.Fill(nameBytes, (byte)'a');
        nameBytes[1023] = 0xE9;
        nameBytes[^1] = (byte)'z';
        var bytes = new byte[fixture.Bytes.Length + nameBytes.Length];
        fixture.Bytes.CopyTo(bytes, 0);
        nameBytes.CopyTo(bytes, fixture.Bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), checked((uint)bytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fixture.SymbolPointers[0]),
            checked((uint)(fixture.Bytes.Length - fixture.SymbolOffset)));
        var expected = new string('a', 1023) + "?" + new string('a', nameBytes.Length - 1025) + "z.strm";
        using var input = new SdatObservedStream(new SdatSparseStream(bytes, bytes.Length, 13));

        Assert.Equal(expected, Assert.Single(SdatArchive.BuildFileList(bytes)).Name);
        Assert.Equal(expected, Assert.Single(SdatArchive.GetFileList(input)).Name);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
    }

    /// <summary>Each existing header rejection retains its precise malformed message on both grammars.</summary>
    /// <param name="fault">The independently selected header fault.</param>
    [Theory]
    [InlineData("short")]
    [InlineData("magic")]
    [InlineData("byte-order")]
    [InlineData("length")]
    [InlineData("header-size")]
    [InlineData("block-count")]
    public void BadHeadersKeepMalformedMessage(string fault)
    {
        var bytes = SdatRetainedFixture.Create([[1]], withInfo: false, withSymbols: false).Bytes;
        switch (fault)
        {
            case "short": bytes = bytes[..63]; break;
            case "magic": bytes[0] = (byte)'X'; break;
            case "byte-order": bytes[4] = 0; break;
            case "length": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1); break;
            case "header-size": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 15); break;
            case "block-count": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), 9); break;
        }
        AssertMalformedParity(bytes, "Not a Nitro SDAT sound archive.");
    }

    /// <summary>FAT admission distinguishes a missing table, impossible count and invalid absolute member ranges.</summary>
    /// <param name="fault">The authored FAT or range fault.</param>
    /// <param name="message">The legacy exception message.</param>
    [Theory]
    [InlineData("missing", "SDAT has no FAT block.")]
    [InlineData("count", "SDAT FAT declares 4294967295 members, which cannot fit.")]
    [InlineData("offset", "SDAT member 0 runs outside the archive.")]
    [InlineData("size", "SDAT member 0 runs outside the archive.")]
    public void FatAndMemberFailuresKeepMalformedMessages(string fault, string message)
    {
        var fixture = SdatRetainedFixture.Create([[1, 2, 3]], withInfo: false, withSymbols: false);
        switch (fault)
        {
            case "missing": fixture.Bytes[fixture.FatOffset] = (byte)'X'; break;
            case "count": BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.FatOffset + 8), uint.MaxValue); break;
            case "offset": BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.FatOffset + 12), uint.MaxValue); break;
            case "size": BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.FatOffset + 16), uint.MaxValue); break;
        }
        AssertMalformedParity(fixture.Bytes, message);
    }

    /// <summary>Relative metadata skips and wrapped absolute block offsets keep their existing exception and fallback boundaries.</summary>
    [Fact]
    public void UnsignedPointerArithmeticKeepsLegacyToleranceAndExceptionParity()
    {
        var fixture = SdatRetainedFixture.Create(["STRM"u8.ToArray()], [(7, 0, "name")]);
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.InfoOffset + 8 + 7 * 4), uint.MaxValue);
        using (var input = new MemoryStream(fixture.Bytes, false))
        {
            Assert.Equal("file/file_0000.strm", Assert.Single(SdatArchive.BuildFileList(fixture.Bytes)).FullName);
            Assert.Equal("file/file_0000.strm", Assert.Single(SdatArchive.GetFileList(input)).FullName);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(16), uint.MaxValue);
        using var wrapped = new SdatObservedStream(new MemoryStream(fixture.Bytes, false));
        wrapped.Position = 9;

        Assert.Throws<ArgumentOutOfRangeException>(() => SdatArchive.BuildFileList(fixture.Bytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => SdatArchive.GetFileList(wrapped));
        Assert.Equal(9, wrapped.Position);
        Assert.False(wrapped.Closed);
    }

    /// <summary>A 40 MiB opaque archive is completely admitted through bounded short reads with fixed workspace.</summary>
    [Fact]
    public void SparseFortyMiBListingPreservesCursorAndUsesBoundedMemory()
    {
        using (var warm = new MemoryStream(SdatRetainedFixture.Create([[1]]).Bytes, false))
        {
            Assert.Single(SdatArchive.GetFileList(warm));
        }
        const int payloadLength = 40 * 1024 * 1024;
        var (prefix, length) = SdatRetainedFixture.Opaque(payloadLength);
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length));
        input.Position = 17;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var entry = Assert.Single(SdatArchive.GetFileList(input));

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("file/file_0000.bin", entry.FullName);
        Assert.Equal(104, entry.Offset);
        Assert.Equal(payloadLength, entry.Size);
        Assert.True(allocated < 4 * 1024 * 1024, $"Sparse SDAT listing allocated {allocated} managed bytes.");
        Assert.Equal(length, input.FurthestRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(17, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
    }

    /// <summary>A late original I/O error or premature EOF precedes malformed grammar and leaves the source borrowed.</summary>
    /// <param name="earlyEof">Whether the source ends early instead of throwing its chosen exception.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullSourceAdmissionPrecedesMalformedGrammar(bool earlyEof)
    {
        var (prefix, length) = SdatRetainedFixture.Opaque(1000);
        prefix[0] = (byte)'X';
        var failure = new IOException("Original SDAT tail failed.");
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length,
            readableLength: earlyEof ? 900 : null))
        {
            ReadFailure = earlyEof ? null : failure,
            FailureOffset = 900
        };
        input.Position = 23;

        var actual = Assert.ThrowsAny<IOException>(() => SdatArchive.GetFileList(input));

        if (!earlyEof)
        {
            Assert.Same(failure, actual);
        }
        Assert.IsNotType<InvalidDataException>(actual);
        Assert.Equal(23, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>The affected private cart fixture is listed and one STRM header is inspected without decoding its soundtrack.</summary>
    [CorpusFact]
    public void RealCartStreamsThirtyNamedTracksAndSelectedMemberHeader()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-11-15, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "Sk8land ROM sample not available");
        using var cart = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(cart);
        var entry = cart.FindByPath("vvobj/generated/sound/sound_stream.sdat");
        Assert.NotNull(entry);
        using var input = cart.OpenRead(entry, TestContext.Current.CancellationToken);
        input.Position = 11;

        var members = SdatArchive.GetFileList(input);

        Assert.Equal(30, members.Count);
        Assert.All(members, member => Assert.Equal("strm", member.Directory));
        Assert.All(members, member => Assert.EndsWith(".strm", member.Name, StringComparison.Ordinal));
        Assert.Contains(members, member => member.Name == "STRM_CALIFORNIA.strm");
        Assert.Contains(members, member => member.Name == "STRM_DRUMS_OF_FIRE.strm");
        Assert.Equal(11, input.Position);
        input.Position = members[0].Offset;
        Span<byte> magic = stackalloc byte[4];
        input.ReadExactly(magic);
        Assert.True(magic.SequenceEqual("STRM"u8));
    }

    /// <summary>Checks an authored malformed fixture through the byte and borrowed stream grammar.</summary>
    /// <param name="bytes">The independently encoded malformed archive.</param>
    /// <param name="message">The unchanged parser diagnostic.</param>
    private static void AssertMalformedParity(byte[] bytes, string message)
    {
        using var input = new SdatObservedStream(new MemoryStream(bytes, false));
        input.Position = 7;
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => SdatArchive.BuildFileList(bytes)).Message);
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => SdatArchive.GetFileList(input)).Message);
        Assert.Equal(7, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>Selects the original name and absolute range without normalizing either.</summary>
    /// <param name="entry">The original FAT occurrence.</param>
    /// <returns>Its complete name and authored physical coordinates.</returns>
    private static (string Name, long Offset, long Size) Describe(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size);
}
