// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Publishes full-canvas GIF frames sequentially with independent adaptive color palettes.</summary>
internal static class StreamingGifWriter
{
    internal static Task WriteAsync(string path, GifClipTiming timing,
        Func<float, CancellationToken, Task<DecodedImage>> capture, CancellationToken token)
    {
        return StagedStreamExport.WriteGeneratedAsync(path, async (output, cancellation) =>
        {
            var encoder = new GifEncoder { ColorTableMode = GifColorTableMode.Global };
            using var frameBytes = new MemoryStream();
            int width = 0, height = 0;
            for (var i = 0; i < timing.FrameCount; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var pixels = await capture(timing.SampleTime(i), cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (i == 0)
                {
                    width = pixels.Width;
                    height = pixels.Height;
                    WriteHeader(output, width, height);
                }
                else if (pixels.Width != width || pixels.Height != height)
                    throw new InvalidDataException("All GIF frames must use the same camera canvas.");

                using var frame = Image.LoadPixelData<Rgba32>(pixels.Pixels.Span, width, height);
                var metadata = frame.Frames.RootFrame.Metadata.GetGifMetadata();
                metadata.FrameDelay = timing.Delay(i);
                metadata.DisposalMethod = GifDisposalMethod.RestoreToBackground;
                frameBytes.SetLength(0);
                await frame.SaveAsGifAsync(frameBytes, encoder, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                WriteFrame(output, frameBytes.GetBuffer().AsSpan(0, checked((int)frameBytes.Length)));
            }
            output.WriteByte(0x3b);
        }, overwrite: true, cancellationToken: token);
    }

    private static void WriteHeader(Stream output, int width, int height)
    {
        Span<byte> screen = stackalloc byte[7];
        screen.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(screen, checked((ushort)width));
        BinaryPrimitives.WriteUInt16LittleEndian(screen[2..], checked((ushort)height));
        screen[4] = 0x70; // Eight-bit color resolution; each image supplies its own palette.
        output.Write("GIF89a"u8);
        output.Write(screen);
        output.Write([0x21, 0xff, 11]);
        output.Write("NETSCAPE2.0"u8);
        output.Write([3, 1, 0, 0, 0]); // Loop continuously.
    }

    // ImageSharp quantizes and LZW-encodes each entire frame. Move that standalone GIF's
    // global palette into its image descriptor so no pixel buffers from other frames are needed.
    private static void WriteFrame(Stream output, ReadOnlySpan<byte> encoded)
    {
        const int startOfPalette = 13;
        if (encoded.Length < startOfPalette || (encoded[10] & 0x80) == 0 || encoded[^1] != 0x3b)
            throw new InvalidDataException("The frame encoder did not supply a complete global-palette GIF.");
        var paletteSize = encoded[10] & 7;
        var palette = encoded.Slice(startOfPalette, 3 * (2 << paletteSize));
        int offset = startOfPalette + palette.Length;
        while (encoded[offset] == 0x21)
        {
            var start = offset;
            var label = encoded[offset + 1];
            offset += 2;
            while (encoded[offset] != 0) offset += 1 + encoded[offset];
            offset++;
            if (label == 0xf9) output.Write(encoded[start..offset]); // Delay, disposal and transparent index.
        }
        if (encoded[offset] != 0x2c || (encoded[offset + 9] & 0x80) != 0)
            throw new InvalidDataException("The frame encoder produced an unexpected GIF image descriptor.");
        output.Write(encoded.Slice(offset, 9)); // Image separator, left, top, width and height.
        output.WriteByte((byte)(0x80 | (encoded[offset + 9] & 0x40) | paletteSize));
        output.Write(palette);
        output.Write(encoded[(offset + 10)..^1]); // Original code size and LZW data blocks.
    }
}
