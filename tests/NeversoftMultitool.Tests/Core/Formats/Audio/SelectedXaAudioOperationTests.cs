using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks registered XA child conversion using native channel identities and existing sample/source lifetime rules.</summary>
public sealed class SelectedXaAudioOperationTests
{
    /// <summary>The actual registration selects native channels rather than row ordinals while preserving complete legacy WAV bytes and prepared input precedence.</summary>
    /// <param name="channel">The original channel byte present in the interleaved source.</param>
    /// <param name="prepared">Whether already-retained encoded bytes must prevent source access.</param>
    /// <param name="rate">The selected channel's first-sector rate.</param>
    /// <param name="channels">The selected channel's original mono or stereo shape.</param>
    /// <returns>Completion after exact output, native names and borrowed source ownership are checked.</returns>
    [Theory]
    [InlineData(2, false, 37800, 1)]
    [InlineData(5, false, 18900, 2)]
    [InlineData(7, true, 37800, 2)]
    public async Task RegisteredNativeChannelPreservesLegacyWaveAndPreparedPrecedence(int channel, bool prepared, int rate, int channels)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        var original = data.ToArray();
        var expected = XaExtractor.ExtractChannelToWav(data, "planned", channel, fixture.Expected);
        Assert.NotNull(expected);
        using var cursor = new StrObservedStream(data) { MaximumRead = 7 };
        using var source = new WavePassThroughTestSource("original.xa", () => prepared
            ? throw new InvalidOperationException("Prepared XA selection must not open its source.")
            : cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "XA", fixture.Actual, "planned")
        {
            BankSampleIndex = channel,
            Payload = prepared ? data : null
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.xa", request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        var destination = Path.Combine(fixture.Actual, $"planned_ch{channel:D2}.wav");
        Assert.Equal([Path.GetFileName(destination)], XaStreamConversionFixture.Files(fixture.Actual));
        var wave = await File.ReadAllBytesAsync(destination, token);
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), wave);
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(channels, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(34)));
        Assert.Equal(wave.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.WasDisposed);
        Assert.Equal(original, data);
        if (!prepared)
        {
            Assert.InRange(cursor.MaximumRequest, 1, XaStreamConversionFixture.SectorBytes);
        }
    }

    /// <summary>Missing, non-audio and invalid native identities produce no output instead of selecting an ordinal, wrapping to a byte or exporting the whole input.</summary>
    /// <param name="prepared">Whether to exercise the original byte helper instead of its source-backed counterpart.</param>
    /// <param name="channel">An absent channel, row ordinal, non-audio identity or integer that would wrap to channel two.</param>
    /// <returns>Completion after no channel output or fallback is installed.</returns>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 258)]
    [InlineData(true, 258)]
    [InlineData(false, 30)]
    [InlineData(true, -1)]
    public async Task RegisteredMissingNativeChannelNeverWrapsOrFallsBack(bool prepared, int channel)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        using var cursor = new StrObservedStream(data) { MaximumRead = 7 };
        using var source = new WavePassThroughTestSource("original.xa", () => prepared
            ? throw new InvalidOperationException("Prepared XA selection must not open its source.")
            : cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "XA", fixture.Actual, "planned")
        {
            BankSampleIndex = channel,
            Payload = prepared ? data : null
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.xa", request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.ErrorMessage);
        Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.WasDisposed);
    }

    /// <summary>Pre-cancellation rejects the selected XA operation before opening or materializing its original source.</summary>
    /// <returns>Completion after the original token, source ownership and untouched output are checked.</returns>
    [Fact]
    public async Task RegisteredPreCancellationPreventsSelectedSourceAccess()
    {
        using var fixture = new XaStreamConversionFixture();
        using var source = new WavePassThroughTestSource("unopened.xa", () =>
            throw new InvalidOperationException("Canceled XA selection must not open its source."));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var request = new AudioConversionRequest(source, source.EntryName, "XA", fixture.Actual, "planned")
        {
            BankSampleIndex = 2
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.xa", request, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
    }

    /// <summary>Interrupted selected decoding preserves an earlier output and propagates the original read error or cancellation token through the registration.</summary>
    /// <param name="cancel">Whether the first compressed payload read cancels rather than raising the original I/O failure.</param>
    /// <returns>Completion after failed staging, exact failure identity and original cursor retirement are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredInterruptedReadPreservesEarlierOutputAndOriginalFailure(bool cancel)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new XaStreamConversionFixture();
        var destination = Path.Combine(fixture.Actual, "planned_ch02.wav");
        byte[] sentinel = [9, 7, 5];
        await File.WriteAllBytesAsync(destination, sentinel, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var cursor = new StrObservedStream(XaStreamConversionFixture.Create("multichannel")) { MaximumRead = 3 };
        var originalFailure = new IOException("Original registered XA read failed.");
        Task? cancellationRequest = null;
        long bytesAtInterruption = -1;
        cursor.AfterRead = () =>
        {
            if (cursor.Position % XaStreamConversionFixture.SectorBytes <= 8)
            {
                return;
            }
            bytesAtInterruption = cursor.BytesRead;
            if (cancel)
            {
                cancellationRequest = cancellation.CancelAsync();
            }
            else
            {
                throw originalFailure;
            }
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "XA", fixture.Actual, "planned")
        {
            BankSampleIndex = 2
        };
        var registry = ApplicationOperations.Create();

        if (cancel)
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>("audio.convert.xa", request, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.NotNull(cancellationRequest);
            await cancellationRequest;
        }
        else
        {
            var failure = await Assert.ThrowsAsync<IOException>(() =>
                registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>("audio.convert.xa", request, cancellation.Token));
            Assert.Same(originalFailure, failure);
        }

        Assert.True(bytesAtInterruption > 0);
        Assert.Equal(bytesAtInterruption, cursor.BytesRead);
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(["planned_ch02.wav"], XaStreamConversionFixture.Files(fixture.Actual));
        Assert.True(cursor.WasDisposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Post-publication source-close failure retains the original completed child path and exact retryable cursor owner.</summary>
    /// <returns>Completion after explicit retirement preserves the already installed legacy WAV.</returns>
    [Fact]
    public async Task RegisteredCloseFailureRetainsInstalledChildAndOriginalOwner()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        var expected = XaExtractor.ExtractChannelToWav(data, "planned", 2, fixture.Expected);
        Assert.NotNull(expected);
        var originalFailure = new IOException("Original registered XA cursor remains held.");
        using var cursor = new AudioRetirementTestStream(data)
        {
            CloseFailure = originalFailure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "XA", fixture.Actual, "planned")
        {
            BankSampleIndex = 2
        };

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.xa", request, token));

        Assert.Same(originalFailure, failure);
        Assert.Same(cursor, failure.Data["AudioSourceInput.InputRetirement"]);
        var destination = Assert.IsType<string>(failure.Data["AudioSourceInput.OperationResult"]);
        Assert.Equal(Path.Combine(fixture.Actual, "planned_ch02.wav"), destination);
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(["planned_ch02.wav"], XaStreamConversionFixture.Files(fixture.Actual));
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
    }
}
