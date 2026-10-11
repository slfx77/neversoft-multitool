using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks streaming sector/frame interpretation, metadata-only access and legacy facade compatibility.</summary>
public sealed class StrStreamReaderTests
{
    /// <summary>Checks raw and RIFF layouts retain exact Form 1/2 pieces while stripping only sync and sector tails.</summary>
    /// <param name="riff">Whether to wrap sectors in RIFF/CDXA.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LayoutsPreserveMixedFormPayloadsAndAudio(bool riff)
    {
        var audio = StrStreamTestFixture.Audio(0xA5);
        var normalized = StrStreamTestFixture.Join(StrStreamTestFixture.Video(7, 0, 2, 0x11), audio,
            StrStreamTestFixture.Video(7, 1, 2, 0x22, form2: true), StrStreamTestFixture.Video(8, value: 0x33));
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var input = new StrObservedStream(data) { MaximumRead = 3 };
        var reader = new StrStreamReader(input);

        var metadata = reader.Scan();
        var first = reader.ReadNextFrame();
        var second = reader.ReadNextFrame();

        Assert.Equal(2, metadata.FrameCount);
        Assert.Equal(3, metadata.SectorsPerFrame);
        Assert.Equal(50.0, metadata.FrameRate);
        Assert.True(metadata.HasAudio);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(7, first.FrameNumber);
        Assert.Equal(2016 + 2292, first.Data.Length);
        Assert.All(first.Data.Take(2016), value => Assert.Equal((byte)0x11, value));
        Assert.All(first.Data.Skip(2016), value => Assert.Equal((byte)0x22, value));
        Assert.Equal(0x1111, first.QuantizationScale);
        Assert.Equal(8, second.FrameNumber);
        Assert.Null(reader.ReadNextFrame());
        Assert.Equal(audio, reader.ExtractAudioSectors());
        Assert.Equal(audio, StrDemuxer.ExtractAudioSectors(data));
        Assert.True(StrDemuxer.IsStrFile(data));
        Assert.Equal(2, StrDemuxer.CountFrames(data));
        Assert.Equal(50.0, StrDemuxer.GetFrameRate(data));
        Assert.False(input.WasDisposed);
        Assert.InRange(input.MaximumRequest, 1, 2336);
    }

    /// <summary>Checks census and skipping use headers only and a separate census does not reset sequential position.</summary>
    [Fact]
    public void MetadataAndSkipNeverReadCompressedPayload()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(10, value: 1),
            StrStreamTestFixture.Video(11, value: 2), StrStreamTestFixture.Video(12, value: 3));
        using var input = new StrObservedStream(data) { HeadersOnly = true };
        var reader = new StrStreamReader(input);
        Assert.True(reader.SkipNextFrame());
        Assert.Equal(3, reader.Scan().FrameCount);
        Assert.Equal(3, reader.CountFrames());
        Assert.True(reader.SkipNextFrame());
        Assert.InRange(input.MaximumRequest, 1, 40);
        input.HeadersOnly = false;

        var third = reader.ReadNextFrame();

        Assert.NotNull(third);
        Assert.Equal(12, third.FrameNumber);
        Assert.All(third.Data, value => Assert.Equal((byte)3, value));
        Assert.False(reader.SkipNextFrame());
        reader.Reset();
        Assert.Equal(10, reader.ReadNextFrame()!.FrameNumber);
    }

    /// <summary>Audio presence comes from the complete frame census without a second sector search or payload reads.</summary>
    /// <param name="riff">Whether sectors use the RIFF/CDXA layout.</param>
    /// <param name="audioPosition">Zero is silent; one, two and three place audio early, late or after the terminal group.</param>
    /// <param name="incompleteFinal">Whether the final video group lacks its second declared chunk.</param>
    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, false)]
    [InlineData(false, 1, true)]
    [InlineData(false, 2, false)]
    [InlineData(false, 2, true)]
    [InlineData(false, 3, false)]
    [InlineData(false, 3, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, false)]
    [InlineData(true, 2, true)]
    [InlineData(true, 3, false)]
    [InlineData(true, 3, true)]
    public void CensusReusesAudioPresenceAcrossLayoutsAndTerminalGroups(bool riff, int audioPosition,
        bool incompleteFinal)
    {
        var sectors = new List<byte[]>();
        for (uint number = 0; number < 4; number++)
        {
            sectors.Add(StrStreamTestFixture.Video(number,
                count: number == 3 && incompleteFinal ? (ushort)2 : (ushort)1, width: 32, height: 16));
        }
        if (audioPosition > 0)
        {
            var index = audioPosition switch { 1 => 1, 2 => 3, _ => 4 };
            sectors.Insert(index, StrStreamTestFixture.Audio(0xA5));
        }
        var normalized = StrStreamTestFixture.Join(sectors.ToArray());
        using var input = new StrObservedStream(riff ? StrStreamTestFixture.Riff(normalized) : normalized);
        var reader = new StrStreamReader(input);
        Assert.True(reader.SkipNextFrame(TestContext.Current.CancellationToken));
        var reads = new int[sectors.Count];
        var bytesBeforeScan = input.BytesRead;
        var previousBytes = bytesBeforeScan;
        var origin = riff ? 60 : 0;
        var stride = riff ? 2352 : 2336;
        input.AfterRead = () =>
        {
            var length = input.BytesRead - previousBytes;
            previousBytes = input.BytesRead;
            Assert.Equal(40, length);
            var offset = input.Position - length - origin;
            Assert.InRange(offset, 0, (sectors.Count - 1L) * stride);
            Assert.Equal(0, offset % stride);
            reads[checked((int)(offset / stride))]++;
        };

        var metadata = reader.Scan(TestContext.Current.CancellationToken);

        input.AfterRead = null;
        Assert.Equal(new StrStreamMetadata(incompleteFinal ? 3 : 4, 32, 16,
            audioPosition == 1 ? 2 : 1, audioPosition > 0), metadata);
        var timingReads = audioPosition == 1 ? 3 : 2;
        var expectedReads = Enumerable.Repeat(1, sectors.Count).ToArray();
        for (var index = 0; index < timingReads; index++)
        {
            expectedReads[index]++;
        }
        Assert.Equal(expectedReads, reads);
        Assert.Equal(40L * (sectors.Count + timingReads), input.BytesRead - bytesBeforeScan);
        Assert.InRange(input.MaximumRequest, 1, 40);
        Assert.Equal(audioPosition > 0, reader.HasAudio(TestContext.Current.CancellationToken));
        Assert.Equal(1, reader.ReadNextFrame(TestContext.Current.CancellationToken)!.FrameNumber);
        reader.Reset();
        Assert.Equal(0, reader.ReadNextFrame(TestContext.Current.CancellationToken)!.FrameNumber);
        Assert.False(input.WasDisposed);
    }

    /// <summary>The cursor's audio observation accumulates through EOF and clears when its existing frame state resets.</summary>
    /// <param name="riff">Whether sectors use RIFF/CDXA offsets.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CursorAudioObservationResetsAndReplaysWithoutChangingFrameGrouping(bool riff)
    {
        var normalized = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), StrStreamTestFixture.Video(1),
            StrStreamTestFixture.Audio(0xA5), StrStreamTestFixture.Video(2), StrStreamTestFixture.Video(3));
        using var input = new StrObservedStream(riff ? StrStreamTestFixture.Riff(normalized) : normalized);
        var cursor = new StrFrameCursor(new StrSectorReader(input, TestContext.Current.CancellationToken), true);
        for (var replay = 0; replay < 2; replay++)
        {
            Assert.False(cursor.HasAudioSeen);
            Assert.Equal(0, cursor.ReadNext(TestContext.Current.CancellationToken)!.FrameNumber);
            Assert.False(cursor.HasAudioSeen);
            Assert.Equal(1, cursor.ReadNext(TestContext.Current.CancellationToken)!.FrameNumber);
            Assert.True(cursor.HasAudioSeen);
            Assert.Equal(2, cursor.ReadNext(TestContext.Current.CancellationToken)!.FrameNumber);
            Assert.Equal(3, cursor.ReadNext(TestContext.Current.CancellationToken)!.FrameNumber);
            Assert.Null(cursor.ReadNext(TestContext.Current.CancellationToken));
            Assert.True(cursor.HasAudioSeen);
            cursor.Reset();
        }
        Assert.False(cursor.HasAudioSeen);
        Assert.False(input.WasDisposed);
        Assert.InRange(input.MaximumRequest, 1, 40);
    }

    /// <summary>Cancellation while reading late audio prevents census publication and preserves independent scan recovery.</summary>
    /// <param name="riff">Whether sectors use RIFF/CDXA offsets.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CanceledAudioHeaderCensusPreservesBorrowedInputAndSequentialCursor(bool riff)
    {
        var normalized = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), StrStreamTestFixture.Video(1),
            StrStreamTestFixture.Audio(0xA5), StrStreamTestFixture.Video(2));
        using var input = new StrObservedStream(riff ? StrStreamTestFixture.Riff(normalized) : normalized);
        var reader = new StrStreamReader(input);
        using var cancellation = new CancellationTokenSource();
        var audioEnd = (riff ? 60 : 0) + 2 * (riff ? 2352 : 2336) + 40;
        input.AfterRead = () =>
        {
            if (input.Position == audioEnd)
            {
                cancellation.Cancel();
            }
        };

        var failure = Assert.Throws<OperationCanceledException>(() => reader.Scan(cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(input.WasDisposed);
        input.AfterRead = null;
        Assert.Equal(new StrStreamMetadata(3, 16, 16, 1, true), reader.Scan(TestContext.Current.CancellationToken));
        Assert.Equal(0, reader.ReadNextFrame(TestContext.Current.CancellationToken)!.FrameNumber);
    }

    /// <summary>Checks repeated chunk indices use their last payload while dimensions remain those of the first recognized sector.</summary>
    [Fact]
    public void DuplicateLastWinsAndFirstDimensionsArePreserved()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0, 1, 2, 0x11, width: 16, height: 32),
            StrStreamTestFixture.Video(0, 0, 2, 0x22, width: 64),
            StrStreamTestFixture.Video(0, 1, 2, 0x33, form2: true, width: 128));
        using var input = new MemoryStream(data, writable: false);
        var reader = new StrStreamReader(input);
        var frame = reader.ReadNextFrame();

        Assert.NotNull(frame);
        Assert.Equal(16, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.All(frame.Data.Take(2016), value => Assert.Equal((byte)0x22, value));
        Assert.All(frame.Data.Skip(2016), value => Assert.Equal((byte)0x33, value));
        Assert.Equal(1, reader.CountFrames());
        var legacy = Assert.Single(StrDemuxer.EnumerateFrames(data));
        Assert.Equal(frame.Data, legacy.Data);
    }

    /// <summary>Checks incomplete, inconsistent, out-of-range and negative-ID groups are skipped without changing later valid groups.</summary>
    [Fact]
    public void InvalidGroupsAndSignedFrameIdsRetainLegacyRules()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(uint.MaxValue),
            StrStreamTestFixture.Video(0, 0, 2), StrStreamTestFixture.Video(0, 1, 1),
            StrStreamTestFixture.Video(1, 0, 2), StrStreamTestFixture.Video(1, 2, 2),
            StrStreamTestFixture.Video(0x80000000), StrStreamTestFixture.Video(2, 0, 2),
            StrStreamTestFixture.Video(3, value: 9));
        using var input = new StrObservedStream(data) { HeadersOnly = true };
        var reader = new StrStreamReader(input);
        Assert.Equal(1, reader.Scan().FrameCount);
        input.HeadersOnly = false;
        var frame = reader.ReadNextFrame();

        Assert.NotNull(frame);
        Assert.Equal(3, frame.FrameNumber);
        Assert.All(frame.Data, value => Assert.Equal((byte)9, value));
        Assert.Equal(1, StrDemuxer.CountFrames(data));
        Assert.Equal(3, Assert.Single(StrDemuxer.EnumerateFrames(data)).FrameNumber);
    }

    /// <summary>Checks unaligned input remains rejected by recognition while legacy data APIs retain the complete raw prefix.</summary>
    [Fact]
    public void LegacyUnalignedPrefixFallbackDoesNotBecomePosterAdmission()
    {
        var sector = StrStreamTestFixture.Video(4);
        var data = StrStreamTestFixture.Join(sector, new byte[] { 0x99 });

        Assert.False(StrDemuxer.IsStrFile(data));
        Assert.Equal(1, StrDemuxer.CountFrames(data));
        Assert.Equal(4, Assert.Single(StrDemuxer.EnumerateFrames(data)).FrameNumber);
        using var input = new MemoryStream(data, writable: false);
        Assert.Throws<NotSupportedException>(() => new StrStreamReader(input));
    }

    /// <summary>Checks timing preserves its first region and default behavior independently of frame completeness.</summary>
    [Fact]
    public void TimingCountsFirstRegionAudioAndPreservesFallback()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Audio(1), StrStreamTestFixture.Video(0, count: 2),
            StrStreamTestFixture.Audio(2), StrStreamTestFixture.Video(0, 1, 2), StrStreamTestFixture.Audio(3),
            StrStreamTestFixture.Video(1), StrStreamTestFixture.Audio(4));
        using var input = new MemoryStream(data, writable: false);
        var reader = new StrStreamReader(input);
        Assert.Equal(4, reader.GetSectorsPerFrame());
        Assert.Equal(37.5, reader.GetFrameRate());
        var invalid = StrStreamTestFixture.Video(0, count: 0);
        using var invalidInput = new MemoryStream(invalid, writable: false);
        var invalidReader = new StrStreamReader(invalidInput);
        Assert.Equal(0, invalidReader.CountFrames());
        Assert.Equal(10, invalidReader.GetSectorsPerFrame());
        Assert.Equal(15.0, StrDemuxer.GetFrameRate(invalid));
    }

    /// <summary>Checks cancellation after a short header read stops scanning and reset permits a fresh sequence.</summary>
    [Fact]
    public void CancellationAfterReadRetainsBorrowedOwnershipAndResetRecovery()
    {
        var data = StrStreamTestFixture.Join(StrStreamTestFixture.Video(0), StrStreamTestFixture.Video(1));
        using var input = new StrObservedStream(data) { MaximumRead = 3 };
        var reader = new StrStreamReader(input);
        using var cancellation = new CancellationTokenSource();
        input.AfterRead = cancellation.Cancel;

        var error = Assert.Throws<OperationCanceledException>(() => reader.ReadNextFrame(cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(input.WasDisposed);
        input.AfterRead = null;
        reader.Reset();
        Assert.Equal(0, reader.ReadNextFrame()!.FrameNumber);
    }

    /// <summary>Checks cancellation before construction never reads source bytes.</summary>
    [Fact]
    public void PreCanceledConstructionDoesNotReadInput()
    {
        using var input = new StrObservedStream(StrStreamTestFixture.Video(0));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => new StrStreamReader(input, cancellationToken: cancellation.Token));

        Assert.Equal(0, input.BytesRead);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Checks oversized dimensions are rejected during census before compressed payload reads.</summary>
    /// <param name="width">Oversized coded width.</param><param name="height">Oversized coded height.</param>
    [Theory]
    [InlineData(2049, 16)]
    [InlineData(16, 2049)]
    [InlineData(2048, 1024)]
    public void PosterDimensionsAreAdmittedBeforePayloadReads(ushort width, ushort height)
    {
        var data = StrStreamTestFixture.Video(0, width: width, height: height);
        using var input = new StrObservedStream(data) { HeadersOnly = true };
        var reader = new StrStreamReader(input);

        Assert.Throws<NotSupportedException>(() => reader.Scan());
        Assert.Equal(1, StrDemuxer.CountFrames(data));
        Assert.InRange(input.MaximumRequest, 1, 40);
    }

    /// <summary>Checks the 16 MiB compressed-frame limit from headers alone without reading any oversized pieces.</summary>
    [Fact]
    public void PosterPayloadBoundIsEnforcedDuringMetadataCensus()
    {
        var count = checked((ushort)(StrStreamReader.MaximumFrameBytes / 2292 + 1));
        var data = new byte[count * 2336];
        for (ushort index = 0; index < count; index++)
        {
            var header = data.AsSpan(index * 2336, 40);
            header[2] = 0x68;
            BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 0x0160);
            BinaryPrimitives.WriteUInt16LittleEndian(header[10..], 0x8001);
            BinaryPrimitives.WriteUInt16LittleEndian(header[12..], index);
            BinaryPrimitives.WriteUInt16LittleEndian(header[14..], count);
            BinaryPrimitives.WriteUInt16LittleEndian(header[24..], 16);
            BinaryPrimitives.WriteUInt16LittleEndian(header[26..], 16);
        }
        using var input = new StrObservedStream(data) { HeadersOnly = true };
        var reader = new StrStreamReader(input);

        Assert.Throws<NotSupportedException>(() => reader.Scan());

        Assert.Equal(1, StrDemuxer.CountFrames(data));
        Assert.InRange(input.MaximumRequest, 1, 40);
    }
}
