using System.Reflection;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks immutable decoder settings through actual frames, source resets and shared poster composition.</summary>
public sealed class Vid1PosterOptionsIntegrationTests
{
    /// <summary>Checks synthetic input decodes one valid intra macroblock and makes the write offset visible in every plane.</summary>
    /// <param name="offset">The explicit plane reconstruction value.</param>
    [Theory]
    [InlineData(128)]
    [InlineData(200)]
    public void CompleteDecoderUsesExplicitOptionsWithoutFallbackMacroblocks(int offset)
    {
        Assert.True(Vid1VideoFile.TryParse(Vid1PosterOptionsFixture.CreateVideo(), "atvi.vid", out var video, out var error), error);
        var options = Vid1PosterOptionsFixture.Options(offset);
        var decoder = new Vid1Decoder(16, 16, options);

        _ = decoder.DecodeFrame(video!.Frames[0]);

        Assert.Equal(1, decoder.LastFrameStats.TotalMacroblocks);
        Assert.Equal(1, decoder.LastFrameStats.DecodedMacroblocks);
        Assert.Equal(0, decoder.LastFrameStats.FailedMacroblocks);
        Assert.Equal(0, decoder.LastFrameStats.ImplicitSkippedMacroblocks);
        Assert.Equal(0, decoder.LastFrameStats.RecoveryCount);
        var context = GetContext(decoder);
        Assert.Same(options, context.Options);
        Assert.All(context.OutputY, pixel => Assert.Equal((byte)offset, pixel));
        Assert.All(context.OutputCb, pixel => Assert.Equal((byte)offset, pixel));
        Assert.All(context.OutputCr, pixel => Assert.Equal((byte)offset, pixel));
    }

    /// <summary>Checks interleaved sources retain distinct options across forward and backward seeks and disposal of another source.</summary>
    [Fact]
    public async Task InterleavedSourcesKeepDistinctColorsThroughReset()
    {
        var data = Vid1PosterOptionsFixture.CreateVideo();
        using var firstInput = new Vid1PosterTestStream(data);
        using var secondInput = new Vid1PosterTestStream(data);
        await using var first = new Vid1PosterStreamSource(firstInput, "atvi.vid", TestContext.Current.CancellationToken,
            Vid1PosterOptionsFixture.Options(128));
        await using var second = new Vid1PosterStreamSource(secondInput, "atvi.vid", TestContext.Current.CancellationToken,
            Vid1PosterOptionsFixture.Options(200));
        foreach (var ordinal in new[] { 0, 2, 0, 1 })
        {
            var position = Vid1PosterTimingFixture.Time(ordinal);
            await first.SeekAsync(position, TestContext.Current.CancellationToken);
            await second.SeekAsync(position, TestContext.Current.CancellationToken);
            var firstFrame = await first.ReadAsync(TestContext.Current.CancellationToken);
            var secondFrame = await second.ReadAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(firstFrame);
            Assert.NotNull(secondFrame);
            Assert.Equal(position, firstFrame.Timestamp);
            Assert.Equal(position, secondFrame.Timestamp);
            Vid1PosterOptionsFixture.AssertColor(firstFrame.Image, 130, 130, 130);
            Vid1PosterOptionsFixture.AssertColor(secondFrame.Image, 255, 128, 255);
        }
        await second.DisposeAsync();
        await first.SeekAsync(TimeSpan.Zero, TestContext.Current.CancellationToken);
        var remaining = await first.ReadAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(remaining);
        Vid1PosterOptionsFixture.AssertColor(remaining.Image, 130, 130, 130);
        Assert.False(firstInput.WasDisposed);
        Assert.False(secondInput.WasDisposed);
    }

    /// <summary>Checks the shared poster wrapper receives the same options as the source, including owned resized output.</summary>
    /// <param name="offset">The explicit reconstruction value.</param><param name="red">Expected red.</param>
    /// <param name="green">Expected green.</param><param name="blue">Expected blue.</param>
    [Theory]
    [InlineData(128, 130, 130, 130)]
    [InlineData(200, 255, 128, 255)]
    public async Task PosterCompositionPreservesExplicitPixelOptions(int offset, int red, int green, int blue)
    {
        using var input = new Vid1PosterTestStream(Vid1PosterOptionsFixture.CreateVideo());
        var options = Vid1PosterOptionsFixture.Options(offset);

        var image = await Vid1Poster.ReadAsync(input, "atvi.vid", 7, 7, TestContext.Current.CancellationToken, options);

        Assert.NotNull(image);
        Assert.Equal(7, image.Width);
        Assert.Equal(7, image.Height);
        Assert.False(input.WasDisposed);
        input.Dispose();
        Vid1PosterOptionsFixture.AssertColor(image, (byte)red, (byte)green, (byte)blue);
    }

    /// <summary>Checks automatic rounding follows each frame while explicit rounding and option ownership survive reference restore.</summary>
    /// <param name="rounding">Null for the frame-derived bit, or an explicit bit.</param><param name="gate">The frame's caller gate.</param>
    /// <param name="expected">The expected effective rounding bit.</param>
    [Theory]
    [InlineData(null, false, 0)]
    [InlineData(null, true, 1)]
    [InlineData(0, true, 0)]
    [InlineData(1, false, 1)]
    public void RoundingAndReferenceRestoreKeepTheSessionOptions(int? rounding, bool gate, int expected)
    {
        Assert.True(Vid1VideoFile.TryParse(Vid1PosterOptionsFixture.CreateVideo(), "atvi.vid", out var video, out var error), error);
        var options = Vid1PosterOptionsFixture.Options(rounding: rounding);
        var decoder = new Vid1Decoder(16, 16, options);
        var frame = video!.Frames[0] with { HasSpecialCallerGate = gate };
        var baseline = decoder.CaptureReferenceState();
        _ = decoder.DecodeFrame(frame);
        var context = GetContext(decoder);
        Assert.Equal(expected, context.SubpixelRoundingBias);

        decoder.Reset();
        decoder.RestoreReferenceState(baseline);
        _ = decoder.DecodeFrame(frame);

        Assert.Same(options, context.Options);
        Assert.Equal(expected, context.SubpixelRoundingBias);
        Assert.Equal(1, decoder.LastFrameStats.DecodedMacroblocks);
        Assert.Equal(0, decoder.LastFrameStats.FailedMacroblocks);
    }

    /// <summary>Reads existing decoder state only for assertions about successfully decoded planes and effective rounding.</summary>
    /// <param name="decoder">The decoder under test.</param><returns>Its retained frame context.</returns>
    private static Vid1FrameContext GetContext(Vid1Decoder decoder)
    {
        var field = typeof(Vid1Decoder).GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<Vid1FrameContext>(field.GetValue(decoder));
    }
}
