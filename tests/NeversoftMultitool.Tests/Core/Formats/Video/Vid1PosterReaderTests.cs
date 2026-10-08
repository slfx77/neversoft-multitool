using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks retained first-frame data, complete census and bounded borrowed-stream reads.</summary>
public sealed class Vid1PosterReaderTests
{
    /// <summary>Checks later-frame tag classification and source-name precedence against the existing complete parser.</summary>
    /// <param name="laterTag">A later VIDD's classification tag.</param><param name="sourceName">The optional variant-bearing name.</param>
    /// <param name="expectedVariant">The independently specified game-variant classification.</param>
    [Theory]
    [InlineData(0x4016, null, Vid1VideoVariant.ThawAtvi)]
    [InlineData(0x2002, null, Vid1VideoVariant.ThawLongForm)]
    [InlineData(0x2107, null, Vid1VideoVariant.Unknown)]
    [InlineData(0x2002, "ATVI.VID", Vid1VideoVariant.ThawAtvi)]
    [InlineData(0x4016, "intro.vid", Vid1VideoVariant.ThawLongForm)]
    public void FirstFrameMatchesLegacyMetadataWhileLaterTagsDetermineVariant(int laterTag, string? sourceName, Vid1VideoVariant expectedVariant)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 32, height: 16, frames:
        [new Vid1SyntheticVideoFrameSpec(0x2107), new Vid1SyntheticVideoFrameSpec((ushort)laterTag)]);
        Assert.True(Vid1VideoFile.TryParse(data, sourceName, out var legacy, out var error), error);
        using var stream = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        stream.Position = data.Length;

        var poster = Vid1PosterReader.Read(stream, sourceName, TestContext.Current.CancellationToken);

        Assert.False(stream.WasDisposed);
        Assert.Equal(legacy!.Width, poster.Width);
        Assert.Equal(legacy.Height, poster.Height);
        Assert.Equal(legacy.FrameRateNumerator, poster.FrameRateNumerator);
        Assert.Equal(legacy.FrameRateDenominator, poster.FrameRateDenominator);
        Assert.Equal(legacy.Variant, poster.Variant);
        Assert.Equal(expectedVariant, poster.Variant);
        Assert.Equal(1, poster.FrameCount);
        Assert.Equal(2, legacy.FrameCount);
        var frame = Assert.Single(poster.Frames);
        var expected = legacy.Frames[0];
        Assert.Equal(expected.Tag16, frame.Tag16);
        Assert.Equal(expected.PreambleClass, frame.PreambleClass);
        Assert.Equal(expected.IsPartial, frame.IsPartial);
        Assert.Equal(expected.FlagBitOffset, frame.FlagBitOffset);
        Assert.Equal(expected.VlcBitOffset, frame.VlcBitOffset);
        Assert.Equal(expected.Quantizer, frame.Quantizer);
        Assert.Equal(expected.CodedPayload, frame.CodedPayload);
        Assert.Equal(expected.Bitstream, frame.Bitstream);
    }

    /// <summary>Checks that a later tag majority selects ATVI while an equal count retains long-form precedence.</summary>
    /// <param name="atviCount">The later ATVI-class tag count.</param><param name="longFormCount">The later long-form tag count.</param>
    /// <param name="expectedVariant">The independent tie/majority result.</param>
    [Theory]
    [InlineData(1, 1, Vid1VideoVariant.ThawLongForm)]
    [InlineData(2, 1, Vid1VideoVariant.ThawAtvi)]
    public void VariantCensusPreservesTieAndMajorityRules(int atviCount, int longFormCount, Vid1VideoVariant expectedVariant)
    {
        var frames = new List<Vid1SyntheticVideoFrameSpec> { new(0x2107) };
        for (var index = 0; index < atviCount; index++) frames.Add(new Vid1SyntheticVideoFrameSpec(0x4016));
        for (var index = 0; index < longFormCount; index++) frames.Add(new Vid1SyntheticVideoFrameSpec(0x2002));
        using var input = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16, frames: frames));

        var poster = Vid1PosterReader.Read(input, null, TestContext.Current.CancellationToken);

        Assert.Equal(expectedVariant, poster.Variant);
        Assert.Single(poster.Frames);
    }

    /// <summary>Checks that later compressed bytes are skipped while their container header and classification tag are inspected.</summary>
    [Fact]
    public void LaterFrameBitstreamIsNotMaterialized()
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16, frames:
        [new Vid1SyntheticVideoFrameSpec(0x2107), new Vid1SyntheticVideoFrameSpec(0x4016, CodedPayload: new byte[65536])]);
        using var stream = new Vid1PosterTestStream(data) { MaximumRead = 5 };

        var poster = Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken);

        Assert.Single(poster.Frames);
        Assert.Equal(Vid1VideoVariant.ThawAtvi, poster.Variant);
        Assert.InRange(stream.BytesRead, 1, 1024);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks that dimensions are admitted before any FRAM or compressed payload read.</summary>
    /// <param name="width">The synthetic declared width.</param><param name="height">The synthetic declared height.</param>
    [Theory]
    [InlineData(2049, 16)]
    [InlineData(16, 2049)]
    [InlineData(1025, 1024)]
    public void ExcessiveDimensionsFailBeforeFrameRead(int width, int height)
    {
        var data = Vid1VideoTestBuilder.CreateVideoVid1(width: width, height: height);
        using var stream = new Vid1PosterTestStream(data) { ReadLimit = 84 };

        Assert.Throws<NotSupportedException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.InRange(stream.MaximumReadEnd, 0, 84);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks that the inclusive dimension and pixel limits admit metadata without allocating a decoder.</summary>
    /// <param name="width">An allowed boundary width.</param><param name="height">The matching boundary height.</param>
    [Theory]
    [InlineData(2048, 512)]
    [InlineData(1024, 1024)]
    public void ExactDimensionAndPixelLimitsRemainAdmitted(int width, int height)
    {
        using var stream = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1(width: width, height: height));
        var file = Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken);
        Assert.Equal(width, file.Width);
        Assert.Equal(height, file.Height);
        Assert.Single(file.Frames);
        Assert.InRange(stream.BytesRead, 1, 1024);
    }

    /// <summary>Checks that a logical oversized first VIDD is rejected without allocating or reading its compressed payload.</summary>
    [Fact]
    public void OversizedFirstFrameFailsBeforePayloadRead()
    {
        var prefix = Vid1VideoTestBuilder.CreateVideoVid1(width: 16, height: 16);
        const int frameOffset = 84;
        const int viddOffset = frameOffset + 32;
        const uint payloadSize = 16 * 1024 * 1024 + 1;
        var viddSize = payloadSize + 8;
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(viddOffset + 4, 4), viddSize);
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(frameOffset + 4, 4), viddSize + 32);
        using var stream = new Vid1PosterTestStream(prefix, frameOffset + 32L + viddSize) { ReadLimit = viddOffset + 8 };

        Assert.Throws<NotSupportedException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks explicit capability failures without consuming or closing the borrowed stream.</summary>
    /// <param name="readable">Whether reads are supported.</param><param name="seekable">Whether seeks are supported.</param>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RequiredStreamCapabilitiesAreChecked(bool readable, bool seekable)
    {
        using var stream = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1()) { Readable = readable, Seekable = seekable };
        Assert.Throws<ArgumentException>(() => Vid1PosterReader.Read(stream, null, TestContext.Current.CancellationToken));
        Assert.Equal(0, stream.BytesRead);
        Assert.False(stream.WasDisposed);
    }

    /// <summary>Checks cancellation both before the first read and during a bounded short-read loop.</summary>
    /// <param name="cancelBeforeRead">Whether the token is canceled before invoking the reader.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationLeavesBorrowedStreamOpen(bool cancelBeforeRead)
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1()) { MaximumRead = 1 };
        if (cancelBeforeRead) cancellation.Cancel();
        else stream.BeforeRead = cancellation.Cancel;

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => Vid1PosterReader.Read(stream, null, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.InRange(stream.BytesRead, 0, 1);
        Assert.False(stream.WasDisposed);
    }
}
