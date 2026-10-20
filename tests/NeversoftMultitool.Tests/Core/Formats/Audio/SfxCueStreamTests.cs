// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded cue parsing against explicit field, grammar and cursor-ownership expectations.</summary>
public sealed class SfxCueStreamTests
{
    /// <summary>Partial reads preserve declared endian fields, widened aliases, duplicate rows and order.</summary>
    /// <param name="bigEndian">Whether to use the N64 layout.</param>
    /// <param name="maximumRead">Maximum bytes returned by one cursor read.</param>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(false, 16)]
    [InlineData(true, 1)]
    [InlineData(true, 3)]
    [InlineData(true, 16)]
    public void ShortReadsPreserveFieldsAndOrderedDuplicates(bool bigEndian, int maximumRead)
    {
        var record = CreateRecord(bigEndian);
        var data = new byte[36];
        record.CopyTo(data, 0);
        record.CopyTo(data, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), uint.MaxValue);
        using var stream = new CueReadStream(data, maximumRead);

        var success = SfxCueResolver.TryParseCues(stream,
            bigEndian ? SfxCueLayout.N64 : SfxCueLayout.LittleEndian, out var cues, out var error);

        Assert.True(success, error);
        Assert.Equal("", error);
        Assert.Equal(2, cues.Count);
        var alias = bigEndian ? unchecked((int)0xFEDCBA98) : 0xBA98;
        Assert.Equal(new SfxCue(0, true, 3, 2, 62, 0x1234, 0x4567, alias), cues[0]);
        Assert.Equal(new SfxCue(1, true, 3, 2, 62, 0x1234, 0x4567, alias), cues[1]);
        Assert.Equal(data.Length, stream.BytesRead);
        Assert.False(stream.Closed);
    }

    /// <summary>Both sentinel forms consume a large virtual zero tail without retaining or seeking it.</summary>
    /// <param name="terminator">Whether a four-byte sentinel replaces the full zero record.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZeroTailUsesBoundedRequestsAndReachesEof(bool terminator)
    {
        var prefix = new byte[terminator ? 20 : 32];
        CreateRecord(false).CopyTo(prefix, 0);
        if (terminator)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(16), uint.MaxValue);
        }

        const long zeroTail = 1024 * 1024 + 7;
        using var stream = new CueReadStream(prefix, 997, zeroTail);

        var success = SfxCueResolver.TryParseCues(stream, SfxCueLayout.LittleEndian,
            out var cues, out var error);

        Assert.True(success, error);
        Assert.Single(cues);
        Assert.Equal(prefix.Length + zeroTail, stream.BytesRead);
        Assert.InRange(stream.LargestRequest, 1, 4096);
        Assert.True(stream.EndReads > 0);
        Assert.False(stream.Closed);
    }

    /// <summary>Malformed tables retain their exact error and publish no partially parsed cue rows.</summary>
    /// <param name="kind">Explicit malformed grammar case.</param>
    [Theory]
    [InlineData("empty")]
    [InlineData("short")]
    [InlineData("missing")]
    [InlineData("incomplete")]
    [InlineData("terminator")]
    [InlineData("zero")]
    [InlineData("padding")]
    [InlineData("no-cues")]
    public void InvalidTablesKeepExactErrorsAndConsumeRequiredInput(string kind)
    {
        var (data, expected) = CreateInvalidTable(kind);
        using var stream = new CueReadStream(data, 3);

        var success = SfxCueResolver.TryParseCues(stream, SfxCueLayout.LittleEndian,
            out var cues, out var error);

        Assert.False(success);
        Assert.Empty(cues);
        Assert.Equal(expected, error);
        Assert.Equal(data.Length, stream.BytesRead);
        Assert.True(stream.EndReads > 0);
        Assert.False(stream.Closed);
    }

    /// <summary>Discovering malformed input does not hide a read failure later in the same input.</summary>
    /// <param name="kind">The earlier semantic error.</param>
    [Theory]
    [InlineData("padding")]
    [InlineData("terminator")]
    [InlineData("zero")]
    [InlineData("no-cues")]
    public void LaterReadFailureOutranksEarlierSemanticError(string kind)
    {
        var (data, _) = CreateInvalidTable(kind);
        var expected = new IOException("late source read failed");
        using var stream = new CueReadStream(data, 5, 127, expected);

        var actual = Assert.Throws<IOException>(() => SfxCueResolver.TryParseCues(stream,
            SfxCueLayout.LittleEndian, out _, out _));

        Assert.Same(expected, actual);
        Assert.Equal(data.Length + 127, stream.BytesRead);
        Assert.False(stream.Closed);
    }

    /// <summary>A reported oversized input is rejected before any cue, tail read or allocation proportional to it.</summary>
    [Fact]
    public void KnownOversizedInputIsRejectedBeforeReading()
    {
        using var stream = new CueReadStream([], 1, reportedLength: (long)Array.MaxLength + 1);

        Assert.Throws<IOException>(() => SfxCueResolver.TryParseCues(stream,
            SfxCueLayout.LittleEndian, out _, out _));

        Assert.Equal(0, stream.BytesRead);
        Assert.Equal(0, stream.ReadCalls);
        Assert.False(stream.Closed);
    }

    /// <summary>Physical parsing retains format errors separately from missing/unreadable-file errors.</summary>
    /// <param name="invalidPadding">Whether the physical cue contains nonzero record padding.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalPathUsesTheSameGrammarAndKeepsFormatErrors(bool invalidPadding)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "cue.sfx");
        var data = new byte[20];
        CreateRecord(false).CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), uint.MaxValue);
        if (invalidPadding)
        {
            data[15] = 1;
        }

        File.WriteAllBytes(path, data);

        var success = SfxPathResolver.TryParseEntries(path, out var cues, out var error);

        Assert.Equal(!invalidPadding, success);
        Assert.Equal(invalidPadding ? "SFX cue record padding is nonzero (not a cue table)" : "", error);
        Assert.Equal(invalidPadding ? 0 : 1, cues.Count);
    }

    /// <summary>Missing files retain the existing physical-input error rather than a grammar error.</summary>
    [Fact]
    public void MissingPhysicalPathKeepsReadFailureMessage()
    {
        using var directory = new AudioConversionTestDirectory();

        var success = SfxPathResolver.TryParseEntries(Path.Combine(directory.Path, "missing.sfx"),
            out var cues, out var error);

        Assert.False(success);
        Assert.Empty(cues);
        Assert.Equal("Failed to read SFX file", error);
    }

    /// <summary>Builds one explicit cue, without borrowing expected field values from the parser.</summary>
    private static byte[] CreateRecord(bool bigEndian)
    {
        var record = new byte[16];
        record[0] = 0xFE;
        record[1] = 3;
        record[2] = 2;
        record[3] = 62;
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(4), 0x1234);
            BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(6), 0x4567);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(8), 0xFEDCBA98);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 0x1234);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), 0x4567);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), 0xBA98);
        }

        return record;
    }

    /// <summary>Pairs malformed bytes with literal preexisting grammar errors.</summary>
    private static (byte[] Data, string Error) CreateInvalidTable(string kind)
    {
        var length = kind switch
        {
            "empty" => 0,
            "short" => 4,
            "missing" or "no-cues" => 16,
            "incomplete" => 17,
            "terminator" or "zero" => 48,
            _ => 32
        };
        var data = new byte[length];
        if (length >= 16 && kind != "no-cues")
        {
            CreateRecord(false).CopyTo(data, 0);
        }

        var error = kind switch
        {
            "empty" or "short" => "Invalid SFX file layout",
            "missing" => "SFX cue table is missing its terminator",
            "incomplete" => "SFX cue table has a nonzero incomplete trailing record",
            "terminator" => "SFX cue table has nonzero data after its terminator",
            "zero" => "SFX cue table has nonzero data after a zero-padding record",
            "padding" => "SFX cue record padding is nonzero (not a cue table)",
            _ => "SFX file contains no cue entries"
        };
        switch (kind)
        {
            case "incomplete": data[16] = 1; break;
            case "terminator":
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), uint.MaxValue);
                data[40] = 1;
                break;
            case "zero": data[40] = 1; break;
            case "padding": data[15] = 1; break;
        }

        return (data, error);
    }

    /// <summary>Forward-only test data plus a virtual zero tail; optional length admits the oversize guard test.</summary>
    private sealed class CueReadStream(byte[] prefix, int maximumRead, long zeroTail = 0,
        Exception? endFailure = null, long? reportedLength = null) : Stream
    {
        public long BytesRead { get; private set; }
        public int ReadCalls { get; private set; }
        public int EndReads { get; private set; }
        public int LargestRequest { get; private set; }
        public bool Closed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => reportedLength.HasValue;
        public override bool CanWrite => false;
        public override long Length => reportedLength ?? throw new NotSupportedException();
        public override long Position
        {
            get => reportedLength.HasValue ? BytesRead : throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Supplies short reads without allocating the virtual padding.</summary>
        public override int Read(Span<byte> buffer)
        {
            ReadCalls++;
            LargestRequest = Math.Max(LargestRequest, buffer.Length);
            var remaining = prefix.Length + zeroTail - BytesRead;
            if (remaining == 0)
            {
                EndReads++;
                if (endFailure != null)
                {
                    throw endFailure;
                }

                return 0;
            }

            var count = (int)Math.Min(remaining, Math.Min(buffer.Length, maximumRead));
            buffer[..count].Clear();
            if (BytesRead < prefix.Length)
            {
                var prefixCount = Math.Min(count, prefix.Length - (int)BytesRead);
                prefix.AsSpan((int)BytesRead, prefixCount).CopyTo(buffer);
            }

            BytesRead += count;
            return count;
        }

        /// <summary>Routes the array overload through the same bounded test cursor.</summary>
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <summary>Records disposal without changing the borrowed-reader contract.</summary>
        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
