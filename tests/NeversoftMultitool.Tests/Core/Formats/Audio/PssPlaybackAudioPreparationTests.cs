// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks retained selected-ADS preparation, exact bounded WAV production, and serialized retryable retirement.</summary>
public sealed class PssPlaybackAudioPreparationTests
{
    /// <summary>One original packet walk supports repeated exact PCM output after the borrowed PSS cursor has retired.</summary>
    /// <returns>Completion after the selected ADS preparation closes independently of its borrowed original cursor.</returns>
    [Fact]
    public async Task PreparedPcmSurvivesOriginalCursorAndDoesNotDemuxAgain()
    {
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.OddPcmBody, 2, 3);
        var bytes = PssPlaybackTestData.PacketizeEngineAds(ads, 43);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 7, seekable: false);
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.False(input.Closed);
        Assert.Equal(1U, preparation.OriginalCodec);
        Assert.True(preparation.Inspection.HasEnginePrivatePrefix);
        await input.DisposeAsync();
        using var first = new MemoryStream();
        using var second = new MemoryStream();

        preparation.WriteWave(first, TestContext.Current.CancellationToken);
        preparation.WriteWave(second, TestContext.Current.CancellationToken);

        AssertWave(first.ToArray(), 2, PssStreamingTestData.OddPcmSamples);
        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.True(first.CanWrite);
        Assert.True(second.CanWrite);
        Assert.Equal(bytes.Length, input.BytesRead);
        Assert.Equal(1, input.DisposeCount);
    }

    /// <summary>Existing ADPCM predictor, arbitrary-interleave, and first-end behavior remain available through retained preparation.</summary>
    /// <returns>Completion after validating independently authored PCM and retiring the private ADS stage.</returns>
    [Fact]
    public async Task PreparedAdpcmRetainsExistingSampleOracle()
    {
        var ads = PssStreamingTestData.CreateAds(PssStreamingTestData.CreateUnalignedAdpcmBody(), 2, 5, 0x10);
        using var input = new MemoryStream(PssPlaybackTestData.PacketizeEngineAds(ads, 19));
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        using var output = new MemoryStream();

        preparation.WriteWave(output, TestContext.Current.CancellationToken);

        Assert.Equal(0x10U, preparation.OriginalCodec);
        AssertWave(output.ToArray(), 2, PssStreamingTestData.CreateUnalignedAdpcmSamples());
        Assert.True(output.CanWrite);
        Assert.True(input.CanRead);
    }

    /// <summary>Absent, unsupported, malformed, and other-audio results deny output without modifying a prior destination.</summary>
    /// <param name="variant">The independent non-admitted packet inventory.</param>
    /// <returns>Completion after retiring any retained unsupported or malformed selected ADS stage.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task NonAdmittedAudioDoesNotWriteDestination(int variant)
    {
        var bytes = variant switch
        {
            0 => PssPlaybackTestData.Pes(0xE0, [1], 3938),
            1 => PssPlaybackTestData.EnginePrivate(PssStreamingTestData.CreateAds([1, 2], 1, 0, 0xDEAD), 3938),
            2 => PssPlaybackTestData.EnginePrivate(PssStreamingTestData.CreateAds([1], 1, 0), 3938),
            _ => PssPlaybackTestData.Packet(0xC0, [1])
        };
        using var input = new MemoryStream(bytes);
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await output.WriteAsync(PssStreamingTestData.PriorOutput, TestContext.Current.CancellationToken);
        var originalCodec = variant switch { 1 => 0xDEADU, 2 => 1U, _ => (uint?)null };

        if (variant == 2)
        {
            Assert.Throws<InvalidDataException>(() => preparation.WriteWave(output, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Throws<NotSupportedException>(() => preparation.WriteWave(output, TestContext.Current.CancellationToken));
        }

        Assert.Equal(originalCodec, preparation.OriginalCodec);
        Assert.Equal(PssStreamingTestData.PriorOutput, output.ToArray());
        Assert.True(output.CanWrite);
    }

    /// <summary>Prepared input and PCM output remain bounded independently of their complete payload size.</summary>
    /// <returns>Completion after checking the requested input windows and actual output write extents.</returns>
    [Fact]
    public async Task InputAndOutputUseBoundedWindows()
    {
        var ads = PssStreamingTestData.CreateAds(new byte[180000], 1, 0);
        var bytes = PssPlaybackTestData.PacketizeEngineAds(ads);
        using var input = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false);
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        var maximumWrite = 0;
        using var output = new Vid1AudioStreamingOutput(buffer => maximumWrite = Math.Max(maximumWrite, buffer.Length));

        preparation.WriteWave(output, TestContext.Current.CancellationToken);

        Assert.InRange(input.MaximumRequested, 1, ushort.MaxValue);
        Assert.InRange(maximumWrite, 1, 64 * 1024);
        Assert.Equal(180044, output.Length);
        Assert.False(input.Closed);
        Assert.False(output.IsDisposed);
    }

    /// <summary>Borrowed-output I/O and cancellation failures propagate without retiring the preparation or output, allowing explicit retry.</summary>
    /// <param name="cancel">Whether the sink cancels the write instead of throwing an original I/O failure.</param>
    /// <returns>Completion after a fresh destination receives the unchanged original PCM.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputFailureKeepsPreparedAdsForRetry(bool cancel)
    {
        var ads = PssStreamingTestData.CreateAds([1, 0, 2, 0], 1, 0);
        using var input = new MemoryStream(PssPlaybackTestData.EnginePrivate(ads, 3938));
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        var expected = new IOException("Borrowed WAV output failed.");
        using var cancellation = new CancellationTokenSource();
        using var output = new Vid1AudioStreamingOutput(_ =>
        {
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                throw expected;
            }
        });

        if (cancel)
        {
            var actual = Assert.ThrowsAny<OperationCanceledException>(() => preparation.WriteWave(output, cancellation.Token));
            Assert.Equal(cancellation.Token, actual.CancellationToken);
        }
        else
        {
            Assert.Same(expected, Assert.Throws<IOException>(() =>
                preparation.WriteWave(output, TestContext.Current.CancellationToken)));
        }
        Assert.False(output.IsDisposed);
        using var retry = new MemoryStream();
        preparation.WriteWave(retry, TestContext.Current.CancellationToken);
        AssertWave(retry.ToArray(), 1, [1, 2]);
    }

    /// <summary>A non-writable destination fails before writing or retiring any borrowed resource.</summary>
    /// <returns>Completion after confirming that a fresh writable stream can still consume the retained ADS.</returns>
    [Fact]
    public async Task ReadOnlyOutputDoesNotConsumeOrRetirePreparedAudio()
    {
        var ads = PssStreamingTestData.CreateAds([1, 0], 1, 0);
        using var input = new MemoryStream(PssPlaybackTestData.EnginePrivate(ads, 3938));
        await using var preparation = PssAudioExtractor.PrepareForPlayback(input, TestContext.Current.CancellationToken);
        using var readOnly = new MemoryStream(PssStreamingTestData.PriorOutput, writable: false);

        Assert.Throws<ArgumentException>(() => preparation.WriteWave(readOnly, TestContext.Current.CancellationToken));

        Assert.Equal(0, readOnly.Position);
        Assert.True(readOnly.CanRead);
        using var retry = new MemoryStream();
        preparation.WriteWave(retry, TestContext.Current.CancellationToken);
        AssertWave(retry.ToArray(), 1, [1]);
    }

    /// <summary>A failed close retains the exact owner, shuts write admission, and permits only explicit disposal retry.</summary>
    /// <returns>Completion after the second close succeeds and later disposal is idempotent.</returns>
    [Fact]
    public async Task FailedRetirementRetainsOwnerAndRejectsNewWrites()
    {
        var expected = new IOException("Retained ADS stage close failed.");
        using var owner = new AudioRetirementTestStream([]) { CloseFailure = expected, CloseFailuresRemaining = 1 };
        var writes = 0;
        var preparation = new PssPlaybackAudioPreparation(
            new PssPlaybackAudioInspection { State = PssPlaybackAudioState.SupportedAds, OriginalAdsCodec = 1 },
            owner, (_, _) => writes++);
        using var output = new MemoryStream();
        preparation.WriteWave(output, TestContext.Current.CancellationToken);

        var actual = await Assert.ThrowsAsync<IOException>(async () => await preparation.DisposeAsync());

        Assert.Same(expected, actual);
        Assert.Equal(1, owner.DisposeAttempts);
        Assert.False(owner.Closed);
        Assert.Throws<ObjectDisposedException>(() => preparation.WriteWave(output, TestContext.Current.CancellationToken));
        Assert.Equal(1, writes);
        await preparation.DisposeAsync();
        await preparation.DisposeAsync();
        Assert.True(owner.Closed);
        Assert.Equal(2, owner.DisposeAttempts);
    }

    /// <summary>Retirement drains an active writer before closing its dependent stage.</summary>
    /// <returns>Completion after deterministic writer release and source-last retirement.</returns>
    [Fact]
    public async Task RetirementDrainsActiveWriterBeforeClosingStage()
    {
        using var releaseWriter = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeWrite = 0;
        using var owner = new AudioRetirementTestStream([]) { BeforeClose = () => Assert.Equal(0, Volatile.Read(ref activeWrite)) };
        var preparation = new PssPlaybackAudioPreparation(
            new PssPlaybackAudioInspection { State = PssPlaybackAudioState.SupportedAds }, owner, (_, token) =>
            {
                Interlocked.Exchange(ref activeWrite, 1);
                entered.SetResult();
                try
                {
                    releaseWriter.Wait(token);
                }
                finally
                {
                    Interlocked.Exchange(ref activeWrite, 0);
                }
            });
        using var output = new MemoryStream();
        var writing = Task.Run(() => preparation.WriteWave(output, TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
        Task? disposing = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            disposing = Task.Run(async () =>
            {
                disposalStarted.SetResult();
                await preparation.DisposeAsync();
            }, TestContext.Current.CancellationToken);
            await disposalStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(owner.Closed);
        }
        finally
        {
            releaseWriter.Set();
            await writing;
            if (disposing is not null)
            {
                await disposing;
            }
            await preparation.DisposeAsync();
        }
        Assert.True(owner.Closed);
        Assert.Equal(1, owner.DisposeAttempts);
        Assert.Throws<ObjectDisposedException>(() => preparation.WriteWave(output, TestContext.Current.CancellationToken));
    }

    /// <summary>Checks exact RIFF fields and independently authored signed PCM values without using a production WAV reader.</summary>
    /// <param name="wave">The actual prepared WAV bytes.</param>
    /// <param name="channels">The expected original channel count.</param>
    /// <param name="expected">The independent complete interleaved PCM oracle.</param>
    private static void AssertWave(byte[] wave, int channels, short[] expected)
    {
        Assert.Equal(44 + expected.Length * sizeof(short), wave.Length);
        Assert.True(wave.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wave.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal((ushort)channels, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22, 2)));
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
        Assert.Equal(expected.Length * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40, 4)));
        var actual = new short[expected.Length];
        for (var index = 0; index < actual.Length; index++)
        {
            actual[index] = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + index * 2, 2));
        }
        Assert.Equal(expected, actual);
    }
}
