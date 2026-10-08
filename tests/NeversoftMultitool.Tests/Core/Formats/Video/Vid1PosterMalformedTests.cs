using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks malformed extents and frame census without requiring later bitstream decoding.</summary>
public sealed class Vid1PosterMalformedTests
{
    /// <summary>Checks that unexpected EOF inside an advertised header extent is classified as malformed input.</summary>
    [Fact]
    public void EarlyStreamEofBecomesInvalidDataWithoutClosingInput()
    {
        using var stream = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1()) { EofAt = 53, MaximumRead = 3 };
        var failure = Assert.Throws<InvalidDataException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.IsType<EndOfStreamException>(failure.InnerException);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks distinct invalid header, parent extent, later-frame and frame-count cases.</summary>
    /// <param name="mutation">The independently selected synthetic corruption.</param>
    [Theory]
    [InlineData("root-tag")]
    [InlineData("root-size")]
    [InlineData("head-tag")]
    [InlineData("zero-width")]
    [InlineData("zero-rate")]
    [InlineData("too-few-frames")]
    [InlineData("too-many-frames")]
    [InlineData("truncated-last-frame")]
    [InlineData("later-child-escape")]
    [InlineData("later-small-vidd")]
    public void MalformedContainerFailsAndLeavesBorrowedStreamOpen(string mutation)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16, frames:
        [new Vid1SyntheticVideoFrameSpec(0x2107), new Vid1SyntheticVideoFrameSpec(0x4016)]);
        const int firstFrame = 84;
        var secondFrame = firstFrame + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(firstFrame + 4));
        switch (mutation)
        {
            case "root-tag": "NOPE"u8.CopyTo(data); break;
            case "root-size": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), uint.MaxValue); break;
            case "head-tag": "NOPE"u8.CopyTo(data.AsSpan(32)); break;
            case "zero-width": BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(56), 0); break;
            case "zero-rate": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(68), 0); break;
            case "too-few-frames": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(60), 3); break;
            case "too-many-frames": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(60), 1); break;
            case "truncated-last-frame": data = data[..^1]; break;
            case "later-child-escape": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(secondFrame + 36), uint.MaxValue); break;
            case "later-small-vidd": BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(secondFrame + 36), 15); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        using var stream = new Vid1PosterTestStream(data) { MaximumRead = 7 };

        Assert.Throws<InvalidDataException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks the existing allowance for zero partial-child padding and rejection of nonzero garbage.</summary>
    /// <param name="trailingByte">The last byte inside the extended FRAM extent.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(0xA5)]
    public void PartialChildPaddingRetainsLegacyAdmission(int trailingByte)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16);
        var frameSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(88));
        Array.Resize(ref data, data.Length + 1);
        data[^1] = (byte)trailingByte;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(88), frameSize + 1);
        Assert.Equal(trailingByte == 0, Vid1VideoFile.TryParse(data, null, out _, out _));
        using var stream = new Vid1PosterTestStream(data);

        if (trailingByte == 0)
            Assert.Single(Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken).Frames);
        else
            Assert.Throws<InvalidDataException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks that a truncated first bitstream retains the complete parser's explicit partial-frame fallback.</summary>
    [Fact]
    public void PartialFirstFrameRetainsLegacyParsedFallback()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16);
        const int viddOffset = 116;
        Array.Resize(ref data, viddOffset + 16);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(viddOffset + 4), 16);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(88), 48);
        Assert.True(Vid1VideoFile.TryParse(data, null, out var legacy, out var error), error);
        Assert.True(legacy!.Frames[0].IsPartial);
        using var stream = new Vid1PosterTestStream(data);

        var poster = Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken);

        var frame = Assert.Single(poster.Frames);
        Assert.True(frame.IsPartial);
        Assert.Equal(legacy.Frames[0].Bitstream, frame.Bitstream);
        Assert.Equal(legacy.Frames[0].CodedPayload, frame.CodedPayload);
        Assert.False(stream.WasDisposed);
    }
}
