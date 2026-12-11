using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Pins the native converter's indexed RGB delivery and literal encoder arguments against the existing conversion behavior.</summary>
/// <remarks>The optional corpus case checks exclusive source reopening and must not overlap other readers of that fixture.</remarks>
[CollectionDefinition(nameof(Vid1IndexedConversionTests), DisableParallelization = true)]
[Collection(nameof(Vid1IndexedConversionTests))]
public sealed class Vid1IndexedConversionTests(TestPaths paths)
{
    private static readonly int[] PresentationOrder = [0, 2, 1, 4, 3, 5];

    /// <summary>The real frame pump preserves eager RGB presentation order, an explicit frame limit and completed-write progress.</summary>
    /// <param name="limit">All synthetic frames or a bounded prefix corresponding to the existing diagnostic frame limit.</param>
    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task IndexedPumpMatchesEagerRgbAndCompletedWriteProgress(int limit)
    {
        var token = TestContext.Current.CancellationToken;
        var data = Vid1DecodedMediaTestFixture.MixedVideo();
        var eager = Vid1DecodedMediaTestFixture.Parse(data);
        var reference = new Vid1PresentationFrameProvider(eager);
        using var expected = new MemoryStream();
        var order = new List<int>();
        for (var ordinal = 0; ordinal < limit; ordinal++)
        {
            var frame = Assert.IsType<Vid1DecodedFrame>(reference.DecodeNextFrame(token));
            order.Add(frame.FrameIndex);
            await expected.WriteAsync(frame.Rgb24, token);
        }
        Assert.Equal(PresentationOrder.Take(limit), order);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 7 };
        var source = Vid1VideoStream.Open(input, "atvi.vid", token);
        using var actual = new MemoryStream();
        var progress = new List<double>();

        await Vid1VideoConverter.PipeNativeFramesAsync(actual, source, limit,
            new VideoConversionProgress(progress.Add), token);

        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.Equal((long)limit * eager.Width * eager.Height * 3, actual.Length);
        Assert.Equal(Enumerable.Range(1, limit).Select(completed => 0.10 + 0.85 * completed / limit), progress);
        Assert.True(actual.CanWrite);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Encoder arguments preserve each track's extent, geometry, rate, mapping and path boundaries.</summary>
    /// <param name="audioTrackCount">No soundtrack or two separately selectable language tracks.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Mp4ArgumentsPreserveOriginalAudioAndVideoPolicies(int audioTrackCount)
    {
        var header = new Vid1VideoHeader(512, 384, 319, 30000, 1001);
        string[] allAudio = ["first language/audio.wav", "second language/audio.wav"];
        var audio = allAudio.Take(audioTrackCount).ToArray();
        const string output = "output folder/original name.mp4";
        var expected = new List<string>
        {
            "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "512x384", "-r", "29.97", "-i", "pipe:0"
        };
        if (audioTrackCount > 0)
        {
            expected.AddRange(["-i", allAudio[0], "-i", allAudio[1], "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0"]);
        }
        expected.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "23", "-pix_fmt", "yuv420p", "-movflags", "+faststart"]);
        if (audioTrackCount > 0)
        {
            expected.AddRange(["-c:a", "aac", "-b:a", "192k", "-metadata:s:a:0", "title=Track 1",
                "-metadata:s:a:1", "title=Track 2"]);
        }
        else
        {
            expected.Add("-an");
        }
        expected.Add(output);

        Assert.Equal(expected, Vid1VideoConverter.BuildNativeDecodeArguments(header, audio, output));
    }

    /// <summary>Native PNG export keeps one output for each piped RGB frame and the original filename pattern.</summary>
    [Fact]
    public void NativeFrameArgumentsPreservePassthroughAndPattern()
    {
        var header = new Vid1VideoHeader(320, 240, 2, 25, 1);
        const string pattern = "output folder/clip_%04d.png";
        string[] expected =
        [
            "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "320x240", "-r", "25.00", "-i", "pipe:0",
            "-fps_mode", "passthrough", pattern
        ];

        Assert.Equal(expected, Vid1VideoConverter.BuildNativeFrameExportArguments(header, pattern));
    }

    /// <summary>The small optional real fixture produces eight exact eager RGB frames without an encoder or retained output copies.</summary>
    [Fact]
    public async Task AvailableAtviNativePumpMatchesEightEagerRgbFrames()
    {
        var token = TestContext.Current.CancellationToken;
        var originalPath = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "atvi.vid");
        Assert.SkipWhen(originalPath is null, "Optional THAW GC 2005-8-22 Final atvi.vid fixture is unavailable.");
        Assert.InRange(new FileInfo(originalPath).Length, 1L, 4L * 1024 * 1024);
        using var fixture = new Vid1RetailTestFolder();
        var path = fixture.CopyFrom(originalPath);
        var data = await File.ReadAllBytesAsync(path, token);
        var originalHash = SHA256.HashData(data);
        var eager = Vid1DecodedMediaTestFixture.Parse(data, Path.GetFileName(path));
        const int limit = 8;
        Assert.SkipWhen(eager.FrameCount < limit, "Optional atvi.vid fixture has fewer than eight presentation frames.");
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
            var source = Vid1VideoStream.Open(input, Path.GetFileName(path), token);
            using var sink = new MemoryStream();

            await Vid1VideoConverter.PipeNativeFramesAsync(sink, source, limit,
                progress: null, cancellationToken: token);

            var frameBytes = eager.Width * eager.Height * 3;
            Assert.Equal((long)limit * frameBytes, sink.Length);
            var reference = new Vid1PresentationFrameProvider(eager);
            for (var ordinal = 0; ordinal < limit; ordinal++)
            {
                token.ThrowIfCancellationRequested();
                var expected = Assert.IsType<Vid1DecodedFrame>(reference.DecodeNextFrame(token));
                var actual = sink.GetBuffer().AsSpan(ordinal * frameBytes, frameBytes);
                Assert.Equal(expected.Rgb24, actual.ToArray());
            }
        }
        finally
        {
            await using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            Assert.Equal(originalHash, await SHA256.HashDataAsync(original, token));
        }
    }
}
