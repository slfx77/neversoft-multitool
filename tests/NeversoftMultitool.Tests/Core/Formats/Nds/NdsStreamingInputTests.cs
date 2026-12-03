using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Checks full-source NDS admission, bounded original reads and unchanged Nitro extraction ownership.</summary>
public sealed class NdsStreamingInputTests
{
    private const int RomSize = 0x8000;
    private const int FatOffset = 0x200;
    private const int FntOffset = 0x240;
    private const int RootOffset = 0x4000;
    private const int ChildOffset = 0x4010;
    private static readonly byte[] RootBytes = [11, 12, 13];
    private static readonly byte[] ChildBytes = [21, 22];

    /// <summary>A nonzero borrowed cursor still lists the complete ROM and preserves the byte API's descriptors.</summary>
    [Fact]
    public void BorrowedListingMatchesByteDescriptorsAndPreservesOriginalPosition()
    {
        var rom = BuildRom();
        using var input = new NdsStreamingTestInput(rom, rom.Length, maximumRead: 3);
        input.Position = 17;

        var entries = NdsRomArchive.GetFileList(input);

        Assert.Equal(NdsRomArchive.BuildFileList(rom).Select(Describe), entries.Select(Describe));
        Assert.Collection(entries,
            header => Assert.Equal(("_system/header.bin", 0L, 0x200L), Describe(header)),
            root => Assert.Equal(("root.bin", (long)RootOffset, (long)RootBytes.Length), Describe(root)),
            child => Assert.Equal(("sub/child.bin", (long)ChildOffset, (long)ChildBytes.Length), Describe(child)));
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.Equal(17, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
    }

    /// <summary>Borrowed extraction writes independently known bytes and retains the caller's cursor and source lifetime.</summary>
    [Fact]
    public void BorrowedExtractionKeepsExactFilesProgressAndOriginalOwnership()
    {
        using var directory = new AudioConversionTestDirectory();
        var rom = BuildRom();
        using var input = new NdsStreamingTestInput(rom, rom.Length, maximumRead: 7);
        input.Position = 19;
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();

        NdsRomArchive.ExtractFiles(input, output, (done, total) => progress.Add((done, total)),
            TestContext.Current.CancellationToken);

        Assert.Equal(rom.AsSpan(0, 0x200).ToArray(), File.ReadAllBytes(Path.Combine(output, "_system", "header.bin")));
        Assert.Equal(RootBytes, File.ReadAllBytes(Path.Combine(output, "root.bin")));
        Assert.Equal(ChildBytes, File.ReadAllBytes(Path.Combine(output, "sub", "child.bin")));
        Assert.Collection(progress, value => Assert.Equal((1, 3), value),
            value => Assert.Equal((2, 3), value), value => Assert.Equal((3, 3), value));
        Assert.Equal(19, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
        Assert.Equal(input.Length, input.FurthestRead);
    }

    /// <summary>Listing admits a 128 MiB opaque extent without a ROM-sized allocation or oversized original reads.</summary>
    [Fact]
    public void VirtualLargeRomListingHasBoundedAllocationsAndCompleteAdmission()
    {
        WarmListing();
        var prefix = BuildRom();
        const long length = 128L * 1024 * 1024;
        using var input = new NdsStreamingTestInput(prefix, length);
        input.Position = 23;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var entries = NdsRomArchive.GetFileList(input);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(3, entries.Count);
        Assert.True(allocated < 4 * 1024 * 1024, $"NDS listing allocated {allocated} managed bytes.");
        Assert.Equal(length, input.FurthestRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(23, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>One large Nitro member is copied through bounded storage rather than a member-sized managed array.</summary>
    [Fact]
    public void VirtualLargeMemberExtractionHasBoundedAllocationsAndExactBytes()
    {
        WarmListing();
        using var directory = new AudioConversionTestDirectory();
        var prefix = BuildRom();
        const int memberLength = 8 * 1024 * 1024;
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(FatOffset), RomSize);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(FatOffset + 4), RomSize + memberLength);
        using var input = new NdsStreamingTestInput(prefix, RomSize + memberLength);
        input.Position = 29;
        var output = Path.Combine(directory.Path, "output");
        var before = GC.GetAllocatedBytesForCurrentThread();

        NdsRomArchive.ExtractFiles(input, output, token: TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 4 * 1024 * 1024, $"NDS extraction allocated {allocated} managed bytes.");
        using var result = File.OpenRead(Path.Combine(output, "root.bin"));
        Assert.Equal(memberLength, result.Length);
        var buffer = new byte[64 * 1024];
        long inspected = 0;
        int count;
        while ((count = result.Read(buffer)) > 0)
        {
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0x5A));
            inspected += count;
        }
        Assert.Equal(memberLength, inspected);
        Assert.Equal(ChildBytes, File.ReadAllBytes(Path.Combine(output, "sub", "child.bin")));
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(29, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>Original opaque-tail failure reporting precedes malformed header grammar and output creation.</summary>
    /// <param name="failIo">Whether the original throws rather than ending prematurely.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteAdmissionFailureWinsBeforeMalformedHeaderAndOutputs(bool failIo)
    {
        using var directory = new AudioConversionTestDirectory();
        var prefix = BuildRom();
        prefix[0x15C] = 0;
        var failure = new IOException("Original NDS opaque-tail read failed.");
        using var input = new NdsStreamingTestInput(prefix, RomSize * 2,
            readableLength: failIo ? RomSize * 2 : RomSize * 2 - 1)
        {
            ReadFailure = failIo ? failure : null,
            FailureOffset = 60000
        };
        input.Position = 31;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.ThrowsAny<IOException>(() => NdsRomArchive.ExtractFiles(input, output,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));

        if (failIo)
        {
            Assert.Same(failure, actual);
        }
        else
        {
            Assert.IsType<EndOfStreamException>(actual);
        }
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(31, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>Initial cancellation is observed before any original read, grammar or output directory creation.</summary>
    [Fact]
    public void InitialCancellationReadsNothingAndKeepsExactToken()
    {
        using var directory = new AudioConversionTestDirectory();
        var prefix = BuildRom();
        prefix[0x15C] = 0;
        using var input = new NdsStreamingTestInput(prefix, prefix.Length);
        input.Position = 37;
        var token = new CancellationToken(true);
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<OperationCanceledException>(() => NdsRomArchive.ExtractFiles(input, output, token: token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(37, input.Position);
        Assert.False(Directory.Exists(output));
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation during admission retains grammar precedence and the original pre-member directory boundary.</summary>
    /// <param name="malformedHeader">Whether header rejection precedes the first member's cancellation check.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringAdmissionKeepsOriginalGrammarAndDirectoryBoundaries(bool malformedHeader)
    {
        using var directory = new AudioConversionTestDirectory();
        var prefix = BuildRom();
        if (malformedHeader)
        {
            prefix[0x15C] = 0;
        }
        using var cancellation = new CancellationTokenSource();
        using var input = new NdsStreamingTestInput(prefix, prefix.Length) { AfterRead = cancellation.Cancel };
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;
        Action extract = () => NdsRomArchive.ExtractFiles(input, output, (_, _) => callbacks++, cancellation.Token);

        if (malformedHeader)
        {
            var actual = Assert.Throws<InvalidDataException>(extract);
            Assert.Equal("Not a Nintendo DS ROM (header/logo CRC or FNT/FAT check failed).", actual.Message);
            Assert.False(Directory.Exists(output));
        }
        else
        {
            var actual = Assert.Throws<OperationCanceledException>(extract);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.True(Directory.Exists(output));
            Assert.Empty(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories));
        }
        Assert.Equal(0, callbacks);
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.False(input.Closed);
    }

    /// <summary>Legacy FNT traversal may read its names beyond the declared FNT size while remaining inside the ROM.</summary>
    [Fact]
    public void NamesBeyondDeclaredFntExtentKeepByteApiBehavior()
    {
        var rom = BuildRom();
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x44), 8);
        FixHeaderCrc(rom);
        using var input = new NdsStreamingTestInput(rom, rom.Length, maximumRead: 2);

        var entries = NdsRomArchive.GetFileList(input);

        Assert.Equal(NdsRomArchive.BuildFileList(rom).Select(Describe), entries.Select(Describe));
        Assert.Contains(entries, entry => entry.FullName == "root.bin");
        Assert.Contains(entries, entry => entry.FullName == "sub/child.bin");
    }

    /// <summary>A malformed signed FNT subtable coordinate retains the original byte-array indexing failure.</summary>
    [Fact]
    public void NegativeFntSubtableKeepsOriginalIndexOutOfRangeFailure()
    {
        var rom = BuildRom();
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(FntOffset), 0x80000000);
        using var input = new NdsStreamingTestInput(rom, rom.Length);
        input.Position = 41;

        Assert.Throws<IndexOutOfRangeException>(() => NdsRomArchive.BuildFileList(rom));
        Assert.Throws<IndexOutOfRangeException>(() => NdsRomArchive.GetFileList(input));

        Assert.Equal(input.Length, input.FurthestRead);
        Assert.Equal(41, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>Both overlay tables resolve valid FAT identities and retain their original system-path ordering.</summary>
    [Fact]
    public void OverlayPathsAndInvalidFileIdsMatchTheByteApi()
    {
        var rom = BuildRom();
        WriteUInt32(rom, 0x50, 0x320);
        WriteUInt32(rom, 0x54, 64);
        WriteUInt32(rom, 0x58, 0x360);
        WriteUInt32(rom, 0x5C, 32);
        WriteUInt32(rom, 0x320 + 0x18, 1);
        WriteUInt32(rom, 0x340 + 0x18, 9);
        WriteUInt32(rom, 0x360 + 0x18, 0);
        FixHeaderCrc(rom);
        using var input = new NdsStreamingTestInput(rom, rom.Length, maximumRead: 3);

        var entries = NdsRomArchive.GetFileList(input);

        Assert.Equal(NdsRomArchive.BuildFileList(rom).Select(Describe), entries.Select(Describe));
        Assert.Equal(5, entries.Count);
        Assert.Equal(("_system/overlay9_0001.bin", (long)ChildOffset, (long)ChildBytes.Length), Describe(entries[1]));
        Assert.Equal(("_system/overlay7_0000.bin", (long)RootOffset, (long)RootBytes.Length), Describe(entries[2]));
    }

    /// <summary>Zero-length Nitro files remain present while reversed or out-of-ROM FAT ranges remain omitted.</summary>
    /// <param name="outsideRom">Whether the invalid child's end exceeds the ROM rather than preceding its start.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZeroSizeAndInvalidFatRangesKeepOriginalRules(bool outsideRom)
    {
        var rom = BuildRom();
        WriteUInt32(rom, FatOffset + 4, RootOffset);
        WriteUInt32(rom, FatOffset + 12, outsideRom ? RomSize + 1 : ChildOffset - 1);
        using var input = new NdsStreamingTestInput(rom, rom.Length);

        var entries = NdsRomArchive.GetFileList(input);

        Assert.Equal(NdsRomArchive.BuildFileList(rom).Select(Describe), entries.Select(Describe));
        Assert.Equal(2, entries.Count);
        Assert.Equal(("root.bin", (long)RootOffset, 0L), Describe(entries[1]));
    }

    /// <summary>Unsafe Nitro output names preserve per-member rejection after the earlier system output succeeds.</summary>
    [Fact]
    public void EscapingNameRetainsEarlierOutputAndOriginalValidationTiming()
    {
        using var directory = new AudioConversionTestDirectory();
        var rom = BuildRom("../escape.bin");
        using var input = new NdsStreamingTestInput(rom, rom.Length);
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();

        var actual = Assert.Throws<InvalidDataException>(() => NdsRomArchive.ExtractFiles(input, output,
            (done, total) => progress.Add((done, total)), TestContext.Current.CancellationToken));

        Assert.Equal("NDS entry '../escape.bin' resolves outside its extraction directory", actual.Message);
        Assert.Equal((1, 3), Assert.Single(progress));
        Assert.Equal(rom.AsSpan(0, 0x200).ToArray(), File.ReadAllBytes(Path.Combine(output, "_system", "header.bin")));
        Assert.False(File.Exists(Path.Combine(directory.Path, "escape.bin")));
        Assert.False(File.Exists(Path.Combine(output, "sub", "child.bin")));
        Assert.False(input.Closed);
    }

    /// <summary>Replacing the original ROM through its Nitro name preserves later bytes captured before output begins.</summary>
    [Fact]
    public async Task PhysicalAliasOverwriteKeepsLaterMembersAndOriginalHeader()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var rom = BuildRom("source.nds");
        var path = Path.Combine(directory.Path, "source.nds");
        await File.WriteAllBytesAsync(path, rom, token);
        var progress = new List<(int, int)>();

        NdsRomArchive.ExtractFiles(path, directory.Path, (done, total) => progress.Add((done, total)), token);

        Assert.Equal(RootBytes, await File.ReadAllBytesAsync(path, token));
        Assert.Equal(ChildBytes, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "sub", "child.bin"), token));
        Assert.Equal(rom.AsSpan(0, 0x200).ToArray(), await File.ReadAllBytesAsync(Path.Combine(directory.Path, "_system", "header.bin"), token));
        Assert.Equal((3, 3), progress[^1]);
    }

    /// <summary>The executable retained route keeps original ROM bytes after path replacement and root admission closes.</summary>
    [Fact]
    public async Task RetainedExecutableJobUsesOriginalSnapshotAfterPathReplacement()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var rom = BuildRom();
        var path = Path.Combine(directory.Path, "source.nds");
        await File.WriteAllBytesAsync(path, rom, token);
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Nds, token);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        var replacement = BuildRom();
        replacement[RootOffset] = 99;
        var replacementPath = Path.Combine(directory.Path, "replacement.nds");
        await File.WriteAllBytesAsync(replacementPath, replacement, token);
        File.Move(replacementPath, path, overwrite: true);
        var output = Path.Combine(directory.Path, "output");

        var result = ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(path, output,
            ArchiveExtractionFormat.Nds, 3, RetainedInput: lease), token);

        Assert.Equal(3, result.ProcessedEntryCount);
        Assert.Equal(RootBytes, await File.ReadAllBytesAsync(Path.Combine(output, "root.bin"), token));
        Assert.Equal(ChildBytes, await File.ReadAllBytesAsync(Path.Combine(output, "sub", "child.bin"), token));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(path, token));
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
    }

    /// <summary>Cancellation from a callback stops only between admitted members, with no check after the last callback.</summary>
    /// <param name="cancelAfterFinal">Whether cancellation follows the final member rather than the first.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CallbackCancellationKeepsPartialOutputsAndFinalBoundary(bool cancelAfterFinal)
    {
        using var directory = new AudioConversionTestDirectory();
        var rom = BuildRom();
        using var input = new NdsStreamingTestInput(rom, rom.Length);
        using var cancellation = new CancellationTokenSource();
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();
        Action extract = () => NdsRomArchive.ExtractFiles(input, output, (done, total) =>
        {
            progress.Add((done, total));
            if (done == (cancelAfterFinal ? total : 1))
            {
                cancellation.Cancel();
            }
        }, cancellation.Token);

        if (cancelAfterFinal)
        {
            extract();
            Assert.Equal((3, 3), progress[^1]);
            Assert.Equal(RootBytes, File.ReadAllBytes(Path.Combine(output, "root.bin")));
            Assert.Equal(ChildBytes, File.ReadAllBytes(Path.Combine(output, "sub", "child.bin")));
        }
        else
        {
            var actual = Assert.Throws<OperationCanceledException>(extract);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.Equal((1, 3), Assert.Single(progress));
            Assert.False(File.Exists(Path.Combine(output, "root.bin")));
            Assert.False(File.Exists(Path.Combine(output, "sub", "child.bin")));
        }
        Assert.True(File.Exists(Path.Combine(output, "_system", "header.bin")));
        Assert.False(input.Closed);
    }

    /// <summary>Failed original retirement prevents a retained NDS listing and is retried only by explicit root disposal.</summary>
    [Fact]
    public async Task RetainedOriginalCloseFailurePreventsPublicationAndRemainsRetryable()
    {
        var rom = BuildRom();
        var failure = new IOException("Original NDS admission close failed.");
        var source = new NdsStreamingTestInput(rom, rom.Length) { DisposeFailure = failure };
        await using var input = new RetainedArchiveInput(source, "missing/source.nds", ArchiveExtractionFormat.Nds);
        var token = TestContext.Current.CancellationToken;

        var actual = Assert.Throws<IOException>(() => input.TryLoadListing(token));

        Assert.Same(failure, actual);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Throws<InvalidOperationException>(() => _ = input.Entries);
        Assert.Equal(source.Length, source.FurthestRead);
        Assert.False(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        var capturedBytes = source.BytesRead;
        Assert.Same(failure, Assert.Throws<IOException>(() => input.TryLoadListing(token)));
        Assert.Equal(capturedBytes, source.BytesRead);
        Assert.Equal(1, source.DisposeAttempts);

        await input.DisposeAsync();

        Assert.True(source.Closed);
        Assert.Equal(2, source.DisposeAttempts);
        Assert.Equal(capturedBytes, source.BytesRead);
    }

    /// <summary>Warms fixed reader initialization outside the measured virtual-source operations.</summary>
    private static void WarmListing()
    {
        var rom = BuildRom();
        using var input = new NdsStreamingTestInput(rom, rom.Length);
        Assert.Equal(3, NdsRomArchive.GetFileList(input).Count);
    }

    /// <summary>Selects descriptor values that are independently specified by the tiny ROM fixture.</summary>
    /// <param name="entry">An original file descriptor.</param>
    /// <returns>Its exact serialized naming path and physical byte extent.</returns>
    private static (string Name, long Offset, long Size) Describe(ArchiveEntry entry) =>
        (entry.FullName, entry.Offset, entry.Size);

    /// <summary>Encodes a root file and one child directory without invoking the production reader or serializer.</summary>
    /// <param name="rootName">The exact root-file name, including deliberately unsafe names in rejection cases.</param>
    /// <param name="childName">The exact file name in the subdirectory.</param>
    /// <returns>A small complete CRC-valid ROM with independent FAT/FNT values.</returns>
    internal static byte[] BuildRom(string rootName = "root.bin", string childName = "child.bin")
    {
        var rom = new byte[RomSize];
        "STREAM"u8.CopyTo(rom);
        "ZZZE"u8.CopyTo(rom.AsSpan(0x0C));
        WriteUInt32(rom, 0x40, FntOffset);
        WriteUInt32(rom, 0x44, 0x80);
        WriteUInt32(rom, 0x48, FatOffset);
        WriteUInt32(rom, 0x4C, 16);
        WriteUInt32(rom, FatOffset, RootOffset);
        WriteUInt32(rom, FatOffset + 4, RootOffset + RootBytes.Length);
        WriteUInt32(rom, FatOffset + 8, ChildOffset);
        WriteUInt32(rom, FatOffset + 12, ChildOffset + ChildBytes.Length);
        RootBytes.CopyTo(rom.AsSpan(RootOffset));
        ChildBytes.CopyTo(rom.AsSpan(ChildOffset));

        const int rootSubOffset = 16;
        var childSubOffset = rootSubOffset + 1 + rootName.Length + 1 + "sub".Length + 2 + 1;
        WriteUInt32(rom, FntOffset, rootSubOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(FntOffset + 6), 2);
        WriteUInt32(rom, FntOffset + 8, childSubOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(FntOffset + 12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(FntOffset + 14), 0xF000);
        var cursor = FntOffset + rootSubOffset;
        WriteName(rom, ref cursor, rootName, directory: false);
        WriteName(rom, ref cursor, "sub", directory: true);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(cursor), 0xF001);
        cursor += 2;
        rom[cursor] = 0;
        cursor = FntOffset + childSubOffset;
        WriteName(rom, ref cursor, childName, directory: false);
        rom[cursor] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x15C), 0xCF56);
        FixHeaderCrc(rom);
        return rom;
    }

    /// <summary>Writes a fixture scalar whose exact byte order is part of the ROM format.</summary>
    /// <param name="rom">The independently encoded small fixture.</param>
    /// <param name="offset">The exact header or FAT coordinate.</param>
    /// <param name="value">The unsigned field's value.</param>
    private static void WriteUInt32(byte[] rom, int offset, int value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(offset), checked((uint)value));

    /// <summary>Writes an ASCII FNT item with its original length and directory-bit encoding.</summary>
    /// <param name="rom">The independently encoded small fixture.</param>
    /// <param name="cursor">The item coordinate, advanced past its name.</param>
    /// <param name="name">The original spelling.</param>
    /// <param name="directory">Whether the item names a child directory.</param>
    private static void WriteName(byte[] rom, ref int cursor, string name, bool directory)
    {
        rom[cursor++] = checked((byte)(name.Length | (directory ? 0x80 : 0)));
        cursor += Encoding.ASCII.GetBytes(name, rom.AsSpan(cursor));
    }

    /// <summary>Computes the header CRC independently using the documented polynomial and initial state.</summary>
    /// <param name="rom">The small fixture whose header identity fields have already been written.</param>
    private static void FixHeaderCrc(byte[] rom)
    {
        ushort crc = 0xFFFF;
        foreach (var value in rom.AsSpan(0, 0x15E))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                var shifted = crc >> 1;
                crc = (ushort)((crc & 1) == 0 ? shifted : shifted ^ 0xA001);
            }
        }
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x15E), crc);
    }
}
