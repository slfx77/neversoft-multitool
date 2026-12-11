using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Compares the one small real VID1 playback fixture with the independent compatibility packet-list decoder.</summary>
public sealed class Vid1PreparedPlaybackParityTests(TestPaths paths)
{
    /// <summary>Prepared playback preserves every first-track sample and legacy seek timing, then releases the unchanged original.</summary>
    [Fact]
    public async Task AvailableAtviAudioMatchesLegacyPcmThroughEofAndSeek()
    {
        var token = TestContext.Current.CancellationToken;
        var originalPath = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "atvi.vid");
        Assert.SkipWhen(originalPath is null, "Optional THAW GC 2005-8-22 Final atvi.vid fixture is unavailable.");
        Assert.SkipWhen(SfdConverter.FindFfmpeg(token) is null, "FFmpeg is unavailable for the optional VID1 audio fixture.");
        Assert.InRange(new FileInfo(originalPath).Length, 1L, 4L * 1024 * 1024);
        using var fixture = new Vid1RetailTestFolder();
        var path = fixture.CopyFrom(originalPath);
        byte[] originalHash;
        await using (var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                         64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            originalHash = await SHA256.HashDataAsync(original, token);
        }

        try
        {
            var expected = await Task.Run(() =>
            {
                Assert.True(Vid1AudioExtractor.TryDecodeToPcm16(path, out var pcm, out var error), error);
                return Assert.IsType<Vid1AudioExtractor.Vid1PcmAudio>(pcm);
            }, token);
            Assert.NotEmpty(expected.Pcm16);
            Assert.Equal(0, expected.Pcm16.Length % (expected.Channels * sizeof(short)));
            Assert.True(Vid1VideoFile.TryParse(path, out var parsed, out var parseError), parseError);
            var video = Assert.IsType<Vid1VideoFile>(parsed);
            Assert.True(video.FrameCount > 8);
            var provider = new Vid1MediaDecoderProvider(Vid1DecoderOptions.Capture());
            await using var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, Path.GetFileName(path)), token);
            Assert.NotNull(decoder);
            Assert.Equal("audio:0", decoder.Selection.AudioTrackId);
            var track = Assert.Single(decoder.Description.Tracks,
                static track => track.Kind == DecodedMediaKind.Audio && track.IsSupported);
            Assert.Equal(new DecodedAudioFormat(expected.SampleRate, expected.Channels), track.Audio);
            var totalFrames = expected.Pcm16.LongLength / (expected.Channels * sizeof(short));
            var samples = new float[4096 * expected.Channels];
            long nextFrame = 0;
            while (nextFrame < totalFrames)
            {
                token.ThrowIfCancellationRequested();
                var read = await decoder.ReadAudioAsync(samples, token);
                Assert.Equal(nextFrame, read.StartFrame);
                Assert.InRange(read.FrameCount, 1, (int)Math.Min(4096, totalFrames - nextFrame));
                AssertAudioBlock(expected, read, samples);
                nextFrame += read.FrameCount;
            }
            var end = await decoder.ReadAudioAsync(samples, token);
            Assert.Equal(totalFrames, end.StartFrame);
            Assert.Equal(0, end.FrameCount);
            Assert.Equal(TimeSpan.FromSeconds((double)expected.Pcm16.Length / expected.BytesPerSecond), end.Timestamp);

            // Legacy playback floors the video frame first, then truncates its PCM byte offset to a complete frame.
            const int videoOrdinal = 7;
            var request = TimeSpan.FromSeconds((videoOrdinal + 0.25) / video.FrameRate);
            var videoPosition = TimeSpan.FromSeconds(videoOrdinal / video.FrameRate);
            var legacyByteOffset = Math.Min(expected.Pcm16.LongLength,
                (long)(videoPosition.TotalSeconds * expected.BytesPerSecond));
            legacyByteOffset -= legacyByteOffset % (expected.Channels * sizeof(short));
            var expectedFrame = legacyByteOffset / (expected.Channels * sizeof(short));
            var expectedPosition = TimeSpan.FromSeconds((double)legacyByteOffset / expected.BytesPerSecond);
            var seek = await decoder.SeekAsync(new DecodedMediaSeekRequest(request, decoder.Selection), token);
            Assert.Equal(expectedPosition, seek.Position);
            var sought = await decoder.ReadAudioAsync(samples, token);
            Assert.Equal(expectedFrame, sought.StartFrame);
            Assert.Equal(expectedPosition, sought.Timestamp);
            Assert.InRange(sought.FrameCount, 1, (int)Math.Min(4096, totalFrames - expectedFrame));
            AssertAudioBlock(expected, sought, samples);
        }
        finally
        {
            // Read-only exclusive access proves decoder retirement released its file handle.
            await using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            Assert.Equal(originalHash, await SHA256.HashDataAsync(original, token));
        }
    }

    /// <summary>Checks exact signed PCM scaling and original byte-derived timestamps without a second playback adapter.</summary>
    /// <param name="expected">The independently remuxed and decoded compatibility result.</param>
    /// <param name="read">The production cursor's complete-frame range.</param>
    /// <param name="samples">The caller-owned destination whose returned prefix is compared.</param>
    private static void AssertAudioBlock(Vid1AudioExtractor.Vid1PcmAudio expected, DecodedAudioReadResult read,
        ReadOnlySpan<float> samples)
    {
        var byteOffset = checked((int)(read.StartFrame * expected.Channels * sizeof(short)));
        Assert.Equal(TimeSpan.FromSeconds((double)byteOffset / expected.BytesPerSecond), read.Timestamp);
        for (var index = 0; index < read.FrameCount * expected.Channels; index++)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(expected.Pcm16.AsSpan(byteOffset + index * sizeof(short)));
            Assert.Equal(sample / 32768f, samples[index]);
        }
    }
}
