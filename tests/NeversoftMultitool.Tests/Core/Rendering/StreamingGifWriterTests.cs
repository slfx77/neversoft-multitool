// SPDX-License-Identifier: 0BSD

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Rendering;

public sealed class StreamingGifWriterTests
{
    [Fact]
    public async Task LocalPalettesAndCumulativeDelaysPreserveACompleteLoop()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-gif-");
        try
        {
            var path = Path.Combine(directory.FullName, "idle.gif");
            var timing = new GifClipTiming(1, 24);
            var times = new List<double>();
            await StreamingGifWriter.WriteAsync(path, timing, (time, _) =>
            {
                var even = times.Count % 2 == 0;
                times.Add(time);
                byte[] rgba = even ? [255, 0, 0, 255, 0, 0, 0, 0] : [0, 0, 0, 0, 0, 255, 0, 255];
                return Task.FromResult(new DecodedImage(2, 1, rgba));
            }, overwrite: true, cancellationToken: TestContext.Current.CancellationToken);
            using var gif = Image.Load<Rgba32>(path);
            Assert.Equal(24, gif.Frames.Count);
            Assert.Equal(0, gif.Metadata.GetGifMetadata().RepeatCount);
            var elapsed = 0;
            for (var i = 0; i < gif.Frames.Count; i++)
            {
                Assert.Equal(i / 24d, times[i]);
                var frame = gif.Frames[i];
                elapsed += frame.Metadata.GetGifMetadata().FrameDelay;
                Assert.InRange(Math.Abs(elapsed - (i + 1) * 100d / 24), 0, .5);
                Assert.Equal((byte)0, frame[(i + 1) % 2, 0].A);
                Assert.Equal(i % 2 == 0 ? new Rgba32(255, 0, 0) : new Rgba32(0, 255, 0), frame[i % 2, 0]);
            }
            Assert.Equal(100, elapsed);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task CancellationDuringCapturePreservesThePreviousFileAndRemovesTheStage()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-gif-cancel-");
        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var path = Path.Combine(directory.FullName, "idle.gif");
            byte[] previous = [1, 2, 3];
            File.WriteAllBytes(path, previous);
            var frames = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                StreamingGifWriter.WriteAsync(path, new GifClipTiming(1, 4), (_, _) =>
                {
                    if (++frames == 2) cancel.Cancel();
                    return Task.FromResult(new DecodedImage(1, 1, new byte[] { 20, 50, 90, 255 }));
                }, overwrite: true, cancellationToken: cancel.Token));
            Assert.Equal(2, frames);
            Assert.Equal(previous, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory.FullName)));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
