using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Exercises prepared PCM bytes, bounded cursor behavior and exact scratch ownership without an external codec.</summary>
public sealed class Vid1PreparedAudioTests
{
    /// <summary>Independent signed PCM retains channel order through bounded reads, backward seeks and the exact endpoint.</summary>
    [Fact]
    public async Task CompletePcmRetainsSamplesBoundedReadsAndIndexedSeeks()
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 2, parent.Path);
        var directory = Path.GetDirectoryName(audio.PcmPath)!;
        const int frames = 20000;
        var bytes = PcmBytes(frames * 2);
        string? oggPath = null;
        Assert.Null(audio.FrameCount);
        Assert.Equal(0L, audio.FramePosition);
        Assert.False(Directory.Exists(directory));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(new float[2], token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.SeekAsync(0, token));

        await audio.PrepareAsync(async (ogg, pcm, cancellation) =>
        {
            oggPath = ogg;
            Assert.Equal(audio.PcmPath, pcm);
            Assert.Equal(directory, Path.GetDirectoryName(ogg));
            await File.WriteAllBytesAsync(ogg, new byte[] { 1, 2, 3 }, cancellation);
            await File.WriteAllBytesAsync(pcm, bytes, cancellation);
        }, token);

        Assert.Equal(32000, audio.SampleRate);
        Assert.Equal(2, audio.Channels);
        Assert.Equal((long)frames, audio.FrameCount);
        Assert.Equal(DecodedMediaSeekKind.Indexed, audio.SeekKind);
        Assert.False(File.Exists(oggPath));
        var samples = new float[frames * 2];
        Array.Fill(samples, float.NaN);
        var first = await audio.ReadAsync(samples, token);
        Assert.Equal(PcmStreamAudioSource.MaximumBufferBytes / sizeof(short), first);
        AssertSamples(samples.AsSpan(0, first), 0);
        Assert.All(samples.Skip(first), sample => Assert.True(float.IsNaN(sample)));
        Assert.Equal(first / 2L, audio.FramePosition);
        var second = await audio.ReadAsync(samples, token);
        Assert.Equal(frames * 2 - first, second);
        AssertSamples(samples.AsSpan(0, second), first);
        Assert.Equal((long)frames, audio.FramePosition);
        Assert.Equal(0, await audio.ReadAsync(samples, token));

        Assert.Equal(11L, await audio.SeekAsync(11, token));
        var small = new float[8];
        Assert.Equal(small.Length, await audio.ReadAsync(small, token));
        AssertSamples(small, 22);
        Assert.Equal(15L, audio.FramePosition);
        Assert.Equal((long)frames, await audio.SeekAsync(frames, token));
        Assert.Equal(0, await audio.ReadAsync(small, token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await audio.SeekAsync(frames + 1, token));
        Assert.Equal((long)frames, audio.FramePosition);
        await audio.DisposeAsync();
        Assert.False(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent.Path));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await audio.ReadAsync(small, token));
    }

    /// <summary>Pre-cancellation retains the original token and never invokes the producer or creates storage.</summary>
    [Fact]
    public async Task PreCanceledPreparationDoesNotInvokeProducerOrCreateStorage()
    {
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(22050, 1, parent.Path);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var invoked = false;

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => audio.PrepareAsync((_, _, _) =>
        {
            invoked = true;
            return Task.CompletedTask;
        }, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(invoked);
        Assert.Null(audio.FrameCount);
        await audio.DisposeAsync();
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent.Path));
    }

    /// <summary>Empty and incomplete interleaved frames are rejected without publishing a cursor, then exact outputs retire.</summary>
    /// <param name="byteCount">An empty payload, half a stereo frame or a complete frame followed by a partial sample.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public async Task InvalidPcmCannotPublishAndFailedPreparationCanRetire(int byteCount)
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 2, parent.Path);
        var directory = Path.GetDirectoryName(audio.PcmPath)!;

        await Assert.ThrowsAsync<InvalidDataException>(() => audio.PrepareAsync(async (ogg, pcm, cancellation) =>
        {
            await File.WriteAllBytesAsync(ogg, new byte[] { 9 }, cancellation);
            await File.WriteAllBytesAsync(pcm, new byte[byteCount], cancellation);
        }, token));

        Assert.Null(audio.FrameCount);
        Assert.True(File.Exists(audio.PcmPath));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await audio.ReadAsync(new float[2], token));
        await audio.DisposeAsync();
        Assert.False(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent.Path));
    }

    /// <summary>A producer that omits PCM fails as a missing output and still releases its completed Ogg file.</summary>
    [Fact]
    public async Task MissingPcmRetiresTheProducerOutput()
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 1, parent.Path);

        await Assert.ThrowsAsync<FileNotFoundException>(() => audio.PrepareAsync((ogg, _, cancellation) =>
            File.WriteAllBytesAsync(ogg, new byte[] { 1 }, cancellation), token));

        Assert.Null(audio.FrameCount);
        await audio.DisposeAsync();
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent.Path));
    }

    /// <summary>Producer failures preserve their original exception and retain partial outputs until explicit retirement.</summary>
    [Fact]
    public async Task ProducerFailureRetainsIdentityAndReleasesPartialFiles()
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 1, parent.Path);
        var expected = new IOException("Synthetic VID1 decoder failure.");
        var directory = Path.GetDirectoryName(audio.PcmPath)!;

        var actual = await Assert.ThrowsAsync<IOException>(() => audio.PrepareAsync(async (ogg, pcm, cancellation) =>
        {
            await File.WriteAllBytesAsync(ogg, new byte[] { 1 }, cancellation);
            await File.WriteAllBytesAsync(pcm, new byte[] { 1, 2 }, cancellation);
            throw expected;
        }, token));

        Assert.Same(expected, actual);
        Assert.Null(audio.FrameCount);
        Assert.True(File.Exists(audio.PcmPath));
        await audio.DisposeAsync();
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>Concurrent disposal cancels admission but retains scratch until a blocked producer has actually returned.</summary>
    [Fact]
    public async Task DisposalCancelsAndDrainsTheProducerBeforeDeletingItsFiles()
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 2, parent.Path);
        var directory = Path.GetDirectoryName(audio.PcmPath)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producerReturned = false;
        CancellationToken producerToken = default;
        var preparation = audio.PrepareAsync(async (ogg, pcm, cancellation) =>
        {
            producerToken = cancellation;
            using var registration = cancellation.Register(() => canceled.TrySetResult());
            await File.WriteAllBytesAsync(ogg, new byte[] { 1 }, cancellation);
            await File.WriteAllBytesAsync(pcm, new byte[] { 0, 1, 2, 3 }, cancellation);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            Assert.True(File.Exists(ogg));
            Assert.True(File.Exists(pcm));
            producerReturned = true;
        }, token);

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Null(audio.FrameCount);
            var firstRelease = audio.DisposeAsync();
            var secondRelease = audio.DisposeAsync();
            var retirement = firstRelease.AsTask();
            var joinedRetirement = secondRelease.AsTask();
            Assert.Same(retirement, joinedRetirement);
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(producerToken.IsCancellationRequested);
            Assert.False(producerReturned);
            Assert.False(retirement.IsCompleted);
            Assert.True(File.Exists(audio.PcmPath));
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await audio.ReadAsync(new float[2], token));
            release.TrySetResult();
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparation);
            Assert.Equal(producerToken, failure.CancellationToken);
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(producerReturned);
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            release.TrySetResult();
            _ = await Record.ExceptionAsync(() => preparation);
            await audio.DisposeAsync();
        }
    }

    /// <summary>Retirement preserves unexpected files and retries the same closed owner after that exact obstruction is removed.</summary>
    [Fact]
    public async Task FailedDirectoryRetirementPreservesForeignFileAndCanRetry()
    {
        var token = TestContext.Current.CancellationToken;
        using var parent = new VideoConversionTestDirectory();
        await using var audio = new Vid1PreparedAudio(32000, 1, parent.Path);
        await audio.PrepareAsync((_, pcm, cancellation) => File.WriteAllBytesAsync(pcm, PcmBytes(4), cancellation), token);
        var directory = Path.GetDirectoryName(audio.PcmPath)!;
        var foreignPath = Path.Combine(directory, "foreign.txt");
        const string sentinel = "This file is not owned by the audio source.";
        await File.WriteAllTextAsync(foreignPath, sentinel, token);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(async () => await audio.DisposeAsync());
            Assert.True(Directory.Exists(directory));
            Assert.False(File.Exists(audio.PcmPath));
            Assert.Equal(sentinel, await File.ReadAllTextAsync(foreignPath, token));
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await audio.ReadAsync(new float[1], token));
            File.Delete(foreignPath);
            await audio.DisposeAsync();
            await audio.DisposeAsync();
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (File.Exists(foreignPath))
            {
                File.Delete(foreignPath);
            }
            await audio.DisposeAsync();
        }
    }

    /// <summary>Encodes an independent signed ramp with both extrema and changing adjacent channels.</summary>
    /// <param name="sampleCount">The number of interleaved samples to encode.</param>
    /// <returns>Exact little-endian signed 16-bit PCM.</returns>
    private static byte[] PcmBytes(int sampleCount)
    {
        var bytes = new byte[sampleCount * sizeof(short)];
        for (var index = 0; index < sampleCount; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(index * sizeof(short)), ExpectedSample(index));
        }
        return bytes;
    }

    /// <summary>Returns the fixture's sample from its absolute position without invoking a decoder.</summary>
    /// <param name="sampleIndex">The interleaved sample index.</param>
    /// <returns>A deterministic signed value covering the 16-bit range.</returns>
    private static short ExpectedSample(int sampleIndex) => (short)((sampleIndex * 31) % 65536 - 32768);

    /// <summary>Compares decoded samples with independently scaled fixture values at their original interleaved positions.</summary>
    /// <param name="samples">The complete returned samples.</param>
    /// <param name="firstSample">The first absolute interleaved sample index.</param>
    private static void AssertSamples(ReadOnlySpan<float> samples, int firstSample)
    {
        for (var index = 0; index < samples.Length; index++)
        {
            Assert.Equal(ExpectedSample(firstSample + index) / 32768f, samples[index]);
        }
    }
}
