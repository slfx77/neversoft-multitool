// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the registered PSS source path without replacing its existing ADS decoding and output policy.</summary>
public sealed class PssSourceInputTests
{
    /// <summary>The independently authored interleaved stereo PCM expected from the selected first ADS stream.</summary>
    private static readonly short[] ExpectedSamples = [1000, -1000, 2000, -2000, 3000, -3000, 4000, -4000];

    /// <summary>Archived forward-only and renamed seekable inputs retain first-stream PCM through one bounded full capture.</summary>
    /// <param name="renamedPhysical">Whether the source has a physical name different from the captured output stem.</param>
    /// <returns>Completion after registered conversion validates exact output, bounded input reads and caller ownership.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSourceUsesBoundedCaptureAndPreservesFirstAdsStream(bool renamedPhysical)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = CreateTwoStreamPss();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: renamedPhysical);
        using var source = new WavePassThroughTestSource("original.pss", () => cursor,
            renamedPhysical ? Path.Combine(directory.Path, "original.pss") : null);

        var result = await ExecuteRegisteredAsync(
            new AudioConversionRequest(source, source.EntryName, "PSS", directory.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        var destination = Path.Combine(directory.Path, "planned.wav");
        AssertExpectedWave(await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Existing physical and explicit-payload routes keep precedence over unavailable source cursors.</summary>
    /// <param name="preparedPayload">Whether original supplied bytes win over the physical-path route.</param>
    /// <returns>Completion after unchanged physical/prepared dispatch produces exact PCM without opening the source adapter.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PhysicalAndPreparedRoutesPreserveTheirOriginalPrecedence(bool preparedPayload)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = PssTestBuilder.CreatePssWithAdsPcm(ExpectedSamples, 48000, 2, 4);
        var input = Path.Combine(directory.Path, "original.pss");
        if (!preparedPayload)
        {
            await File.WriteAllBytesAsync(input, bytes, TestContext.Current.CancellationToken);
        }
        using var source = new WavePassThroughTestSource("original.pss",
            () => throw new InvalidOperationException("The preserved route must not open its adapter."), input);
        var request = new AudioConversionRequest(source, source.EntryName, "PSS", directory.Path, "original")
        {
            Payload = preparedPayload ? bytes : null
        };

        var result = await ExecuteRegisteredAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        AssertExpectedWave(await File.ReadAllBytesAsync(Path.Combine(directory.Path, "original.wav"),
            TestContext.Current.CancellationToken));
        if (!preparedPayload)
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
        }
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A complete malformed source keeps the byte decoder's ordinary error and leaves a prior WAV untouched.</summary>
    /// <returns>Completion after the full original cursor retires before the unchanged codec failure is returned.</returns>
    [Fact]
    public async Task MalformedSourcePreservesCodecResultAndExistingOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = "No PSS audio packets are present."u8.ToArray();
        var expected = PssAudioExtractor.ConvertToWav(bytes, "expected", Path.Combine(directory.Path, "not-created"));
        var destination = Path.Combine(directory.Path, "planned.wav");
        byte[] prior = [5, 4, 3, 2, 1];
        await File.WriteAllBytesAsync(destination, prior, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: false);
        using var source = new WavePassThroughTestSource("malformed.pss", () => cursor);

        var result = await ExecuteRegisteredAsync(
            new AudioConversionRequest(source, source.EntryName, "PSS", directory.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(expected.Skipped, result.Skipped);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.Equal(prior, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "not-created")));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Read and completed-capture close failures remain outside codec normalization and prevent decoder output before retry.</summary>
    /// <param name="variant">Read failure alone, read plus close failure, or valid completed input with a failed predecode close.</param>
    /// <returns>Completion after preserving the original exception identity and explicitly retiring any marked cursor.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OriginalInputFailureAndRetryableClosePreventDecoderOutput(int variant)
    {
        using var directory = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original PSS source read failed.");
        var closeFailure = new IOException("Original PSS cursor close failed.");
        var readFails = variant != 2;
        var closeFails = variant != 0;
        byte[] bytes = readFails ? [] : PssTestBuilder.CreatePssWithAdsPcm(ExpectedSamples, 48000, 2, 4);
        using var cursor = new AudioRetirementTestStream(bytes)
        {
            ReadFailure = readFails ? readFailure : null,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = closeFails ? 1 : 0
        };
        using var source = new WavePassThroughTestSource("invalid.pss", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => ExecuteRegisteredAsync(
            new AudioConversionRequest(source, source.EntryName, "PSS", directory.Path, "planned"),
            TestContext.Current.CancellationToken));

        Assert.Same(closeFails ? closeFailure : readFailure, actual);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
        if (closeFails)
        {
            Assert.False(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Same(readFails ? readFailure : null, actual.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
            var retirement = AudioSourceInput.GetRetirement(actual);
            Assert.NotNull(retirement);
            Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
            await retirement.DisposeAsync();
            Assert.Equal(2, cursor.DisposeAttempts);
        }
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Pre-admission and capture cancellation preserve the caller token and an existing output without entering the decoder.</summary>
    /// <param name="preCanceled">Whether cancellation precedes any source opening.</param>
    /// <returns>Completion after canceled preparation closes only admitted inputs and preserves the prior output.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreservesTokenAndExistingOutput(bool preCanceled)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = CreateTwoStreamPss();
        var destination = Path.Combine(directory.Path, "planned.wav");
        byte[] prior = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(destination, prior, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        if (preCanceled)
        {
            await cancellation.CancelAsync();
        }
        Task? canceled = null;
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false)
        {
            AfterRead = _ => canceled = cancellation.CancelAsync()
        };
        using var source = new WavePassThroughTestSource("original.pss", () => cursor);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteRegisteredAsync(
            new AudioConversionRequest(source, source.EntryName, "PSS", directory.Path, "planned"), cancellation.Token));

        if (!preCanceled)
        {
            Assert.NotNull(canceled);
            await canceled;
        }
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(preCanceled ? 0 : 1, source.Opens);
        Assert.Equal(!preCanceled, cursor.Closed);
        Assert.Equal(preCanceled ? 0 : 1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(prior, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Executes the actual PSS capability registered around the common portable audio converter.</summary>
    /// <param name="request">The exact original source, optional prepared payload and output plan.</param>
    /// <param name="token">The original conversion token.</param>
    /// <returns>The unchanged decoder result after the capability's input lifetime has completed.</returns>
    private static Task<AudioConvertResult> ExecuteRegisteredAsync(AudioConversionRequest request, CancellationToken token)
    {
        var registry = new CapabilityRegistry();
        AudioConversionOperations.Register(registry);
        return registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>("audio.convert.pss", request, token);
    }

    /// <summary>Builds two independently identified ADS tracks after bounded video packets spanning multiple capture chunks.</summary>
    /// <returns>A complete PSS carrier whose first track matches ExpectedSamples and whose second track must be ignored.</returns>
    private static byte[] CreateTwoStreamPss()
    {
        var selected = PssTestBuilder.CreatePssWithAdsPcm(ExpectedSamples, 48000, 2, 4);
        var otherSamples = ExpectedSamples.Select(static sample => (short)-sample).ToArray();
        var ignored = PssTestBuilder.CreatePssWithAdsPcm(otherSamples, 48000, 2, 4);
        for (var offset = 0; offset < ignored.Length;)
        {
            ignored[offset + 6] = 0xA1;
            offset += 6 + BinaryPrimitives.ReadUInt16BigEndian(ignored.AsSpan(offset + 4, 2));
        }
        using var carrier = new MemoryStream();
        Span<byte> videoHeader = stackalloc byte[6] { 0, 0, 1, 0xE0, 0xFF, 0xFF };
        var video = new byte[ushort.MaxValue];
        for (var index = 0; index < 2; index++)
        {
            carrier.Write(videoHeader);
            carrier.Write(video);
        }
        carrier.Write(selected);
        carrier.Write(ignored);
        return carrier.ToArray();
    }

    /// <summary>Checks WAV metadata and every independently specified interleaved PCM value without another decoder.</summary>
    /// <param name="wave">The actual published WAV bytes.</param>
    private static void AssertExpectedWave(byte[] wave)
    {
        Assert.Equal(44 + ExpectedSamples.Length * sizeof(short), wave.Length);
        Assert.True(wave.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wave.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22, 2)));
        for (var index = 0; index < ExpectedSamples.Length; index++)
        {
            Assert.Equal(ExpectedSamples[index], BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + index * 2, 2)));
        }
    }
}
