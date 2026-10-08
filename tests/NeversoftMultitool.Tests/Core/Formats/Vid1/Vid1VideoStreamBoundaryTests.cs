using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Checks borrowed-stream failure recovery and eager-parser compatibility at VID1 container boundaries.</summary>
public sealed class Vid1VideoStreamBoundaryTests
{
    /// <summary>Already canceled opening and indexed frame reads perform no source I/O or ownership transfer.</summary>
    [Fact]
    public void PreCanceledOpenAndFrameReadLeaveSourceUntouched()
    {
        using var input = new Vid1PosterTestStream(TwoFrames()) { MaximumRead = 3 };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var openError = Assert.ThrowsAny<OperationCanceledException>(() => Vid1VideoStream.Open(input, null,
            cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, openError.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        var video = Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        var readsBeforeFrame = input.BytesRead;

        var frameError = Assert.ThrowsAny<OperationCanceledException>(() => video.ReadFrame(1,
            cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, frameError.CancellationToken);
        Assert.Equal(readsBeforeFrame, input.BytesRead);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Cancellation between short reads stops promptly and permits reopening or retrying the interrupted frame.</summary>
    /// <param name="duringOpen">Whether cancellation interrupts indexing instead of a subsequent frame read.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShortReadCancellationCanBeRetriedWithoutReplacingTheSource(bool duringOpen)
    {
        var data = TwoFrames();
        var expected = ParseReference(data);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        var video = duringOpen
            ? null
            : Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var readCalls = 0;
        input.BeforeRead = () =>
        {
            readCalls++;
            if (readCalls == 2)
            {
                cancellation.Cancel();
            }
        };

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            if (duringOpen)
            {
                Vid1VideoStream.Open(input, null, cancellationToken: cancellation.Token);
            }
            else
            {
                video!.ReadFrame(1, cancellationToken: cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(2, readCalls);
        Assert.False(input.WasDisposed);
        input.BeforeRead = null;
        video ??= Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected.Frames[1].Bitstream,
            video.ReadFrame(1, cancellationToken: TestContext.Current.CancellationToken).Bitstream);
        Assert.Equal(expected.Frames[0].CodedPayload,
            video.ReadFrame(0, cancellationToken: TestContext.Current.CancellationToken).CodedPayload);
        Assert.False(input.WasDisposed);
    }

    /// <summary>A source I/O failure propagates unchanged and leaves the same borrowed source available for a later retry.</summary>
    /// <param name="duringOpen">Whether the source fails while indexing rather than materializing a frame.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SourceIoFailurePropagatesExactlyAndRecoveryReadsTheRequestedFrame(bool duringOpen)
    {
        var data = TwoFrames();
        var expected = ParseReference(data);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        var video = duringOpen
            ? null
            : Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        var failure = new IOException("Synthetic VID1 source read failure.");
        var readCalls = 0;
        input.BeforeRead = () =>
        {
            readCalls++;
            if (readCalls == 2)
            {
                throw failure;
            }
        };

        var error = Assert.Throws<IOException>(() =>
        {
            if (duringOpen)
            {
                Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
            }
            else
            {
                video!.ReadFrame(1, cancellationToken: TestContext.Current.CancellationToken);
            }
        });

        Assert.Same(failure, error);
        Assert.Equal(2, readCalls);
        Assert.False(input.WasDisposed);
        input.BeforeRead = null;
        video ??= Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected.Frames[1].Bitstream,
            video.ReadFrame(1, cancellationToken: TestContext.Current.CancellationToken).Bitstream);
        Assert.Equal(expected.FrameCount, video.Header.FrameCount);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Invalid chunk extents, fixed metadata and declared frame counts fail with the eager parser's admission policy.</summary>
    /// <param name="mutation">The independently authored malformed field or extent.</param>
    [Theory]
    [InlineData("root-tag")]
    [InlineData("root-size")]
    [InlineData("head-tag")]
    [InlineData("zero-width")]
    [InlineData("zero-rate")]
    [InlineData("too-few-frames")]
    [InlineData("too-many-frames")]
    [InlineData("truncated-frame")]
    [InlineData("child-escape")]
    public void MalformedContainerMatchesEagerRejection(string mutation)
    {
        var data = TwoFrames();
        switch (mutation)
        {
            case "root-tag":
                "NOPE"u8.CopyTo(data);
                break;
            case "root-size":
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), uint.MaxValue);
                break;
            case "head-tag":
                "NOPE"u8.CopyTo(data.AsSpan(32));
                break;
            case "zero-width":
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(56), 0);
                break;
            case "zero-rate":
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(68), 0);
                break;
            case "too-few-frames":
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(60), 3);
                break;
            case "too-many-frames":
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(60), 1);
                break;
            case "truncated-frame":
                data = data[..^1];
                break;
            case "child-escape":
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(120), uint.MaxValue);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        Assert.False(Vid1VideoFile.TryParse(data, null, out var expected, out _));
        Assert.Null(expected);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };

        Assert.Throws<InvalidDataException>(() => Vid1VideoStream.Open(input, null,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(input.WasDisposed);
    }

    /// <summary>Inner partial-child padding and ignored outer trailers keep their distinct legacy acceptance rules.</summary>
    /// <param name="trailer">The location and shape of the extra bytes.</param>
    /// <param name="accepted">Whether the eager parser accepts the authored boundary.</param>
    [Theory]
    [InlineData("inner-zero", true)]
    [InlineData("inner-nonzero", false)]
    [InlineData("outer-zero", true)]
    [InlineData("outer-short-nonzero", true)]
    [InlineData("outer-other-chunk", true)]
    [InlineData("outer-invalid-chunk", false)]
    public void PaddingAndTrailerCompatibilityMatchesEagerParser(string trailer, bool accepted)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16);
        switch (trailer)
        {
            case "inner-zero":
            case "inner-nonzero":
                var originalFrameSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(88));
                Array.Resize(ref data, data.Length + 1);
                data[^1] = trailer == "inner-zero" ? (byte)0 : (byte)0xA5;
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(88), originalFrameSize + 1);
                break;
            case "outer-zero":
                data = data.Concat(new byte[9]).ToArray();
                break;
            case "outer-short-nonzero":
                data = data.Concat(new byte[] { 0xA5, 0xB6, 0xC7 }).ToArray();
                break;
            case "outer-other-chunk":
                data = data.Concat(Vid1VideoTestBuilder.BuildChunk("TAIL", new byte[12]))
                    .Concat(new byte[] { 0xA5 }).ToArray();
                break;
            case "outer-invalid-chunk":
                data = data.Concat(new byte[] { 0xA5, 0, 0, 0, 0, 0, 0, 0 }).ToArray();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(trailer));
        }

        Assert.Equal(accepted, Vid1VideoFile.TryParse(data, null, out var expected, out _));
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        if (accepted)
        {
            Assert.NotNull(expected);
            var video = Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(expected.FrameCount, video.Header.FrameCount);
            Assert.Equal(Assert.Single(expected.Frames).Bitstream,
                video.ReadFrame(0, cancellationToken: TestContext.Current.CancellationToken).Bitstream);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => Vid1VideoStream.Open(input, null,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.False(input.WasDisposed);
    }

    /// <summary>Original filename overrides remain case-insensitive and take precedence over contrary frame tags.</summary>
    /// <param name="sourceName">The caller's original input path or absent filename context.</param>
    /// <param name="tag">A frame tag from the opposite or selected format family.</param>
    /// <param name="expectedVariant">The independently specified legacy classification.</param>
    [Theory]
    [InlineData(null, 0x2002, Vid1VideoVariant.ThawLongForm)]
    [InlineData("movie.vid", 0x4016, Vid1VideoVariant.ThawAtvi)]
    [InlineData("folder/InTrO.vid", 0x4016, Vid1VideoVariant.ThawLongForm)]
    [InlineData("folder/ATVI.vid", 0x2002, Vid1VideoVariant.ThawAtvi)]
    public void FilenamePrecedenceMatchesEagerParser(string? sourceName, ushort tag, Vid1VideoVariant expectedVariant)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16,
            frames: [new Vid1SyntheticVideoFrameSpec(tag)]);
        var expected = ParseReference(data, sourceName);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };

        var video = Vid1VideoStream.Open(input, sourceName, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expectedVariant, expected.Variant);
        Assert.Equal(expected.Variant, video.Variant);
        var seek = video.GetSeekFrameInfo(0);
        Assert.Equal(expected.Frames[0].PreambleClass, seek.PreambleClass);
        Assert.Equal(expected.Frames[0].IsPartial, seek.IsPartial);
        Assert.Equal(expected.Frames[0].CodedPayload.Length > 0, seek.HasCodedPayload);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Creates two small distinct payloads so interrupted indexed reads can be retried in either order.</summary>
    private static byte[] TwoFrames()
    {
        return Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16, frames:
        [
            new Vid1SyntheticVideoFrameSpec(0x2107, CodedPayload: [0x11, 0x22, 0x33, 0x44]),
            new Vid1SyntheticVideoFrameSpec(0x2107, CodedPayload: [0x55, 0x66, 0x77, 0x88])
        ]);
    }

    /// <summary>Requires the independent eager parser to accept a valid fixture before using its result as a reference.</summary>
    private static Vid1VideoFile ParseReference(byte[] data, string? sourceName = null)
    {
        Assert.True(Vid1VideoFile.TryParse(data, sourceName, out var file, out var error), error);
        Assert.NotNull(file);
        return file;
    }
}
