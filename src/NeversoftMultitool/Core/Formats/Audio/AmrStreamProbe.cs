namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Validates the existing AMR NB/WB frame layout with fixed storage and no seeking.</summary>
internal static class AmrStreamProbe
{
    /// <summary>The complete mobile carrier limit retained by the original byte probe.</summary>
    internal const int MaximumBytes = 64 * 1024 * 1024;

    /// <summary>Reads one complete carrier from the current cursor position without taking ownership.</summary>
    /// <param name="input">The borrowed readable cursor; forward-only short reads are supported.</param>
    /// <param name="cancellationToken">Cancels each bounded read.</param>
    /// <returns>Original mono rate and sample count, or null for malformed, empty or oversized input.</returns>
    /// <exception cref="IOException">The original read fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels validation.</exception>
    internal static MobileAudioFormatSupport.Info? Read(Stream input, CancellationToken cancellationToken)
    {
        Span<byte> prefix = stackalloc byte[6];
        return ReadBlock(input, prefix, cancellationToken)
            ? ReadAfterPrefix(input, prefix, cancellationToken)
            : null;
    }

    /// <summary>Completes validation after the discriminator has consumed the first six bytes.</summary>
    /// <param name="input">The borrowed cursor immediately following the prefix.</param>
    /// <param name="prefix">The original six discriminator bytes.</param>
    /// <param name="cancellationToken">Cancels every frame read.</param>
    /// <returns>The same metadata and admission verdict as the complete byte probe.</returns>
    /// <exception cref="IOException">The original read fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels validation.</exception>
    internal static MobileAudioFormatSupport.Info? ReadAfterPrefix(Stream input, ReadOnlySpan<byte> prefix,
        CancellationToken cancellationToken)
    {
        var wide = prefix.SequenceEqual("#!AMR-"u8);
        if (!wide && !prefix.SequenceEqual("#!AMR\n"u8))
        {
            return null;
        }
        Span<byte> frame = stackalloc byte[60];
        if (wide && (!ReadBlock(input, frame[..3], cancellationToken) || !frame[..3].SequenceEqual("WB\n"u8)))
        {
            return null;
        }
        long bytes = wide ? 9 : 6;
        long frames = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(frame[..1]);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                if (frames == 0)
                {
                    return null;
                }
                var rate = wide ? 16000 : 8000;
                var samples = frames * (wide ? 320L : 160L);
                return new MobileAudioFormatSupport.Info("AMR", rate, 1, samples);
            }
            var header = frame[0];
            var size = FrameSize(wide, (header >> 3) & 15);
            if ((header & 0x83) != 0 || size == 0 || bytes + size > MaximumBytes
                || !ReadBlock(input, frame[..(size - 1)], cancellationToken))
            {
                return null;
            }
            bytes += size;
            frames++;
        }
    }

    /// <summary>Returns the original complete frame size, including its header.</summary>
    /// <param name="wide">Whether the carrier declares AMR-WB.</param>
    /// <param name="type">The four-bit frame type from the authored header.</param>
    /// <returns>The original size, or zero for a reserved type.</returns>
    internal static int FrameSize(bool wide, int type)
    {
        ReadOnlySpan<int> sizes = wide
            ? [18, 24, 33, 37, 41, 47, 51, 59, 61, 6, 0, 0, 0, 0, 1, 1]
            : [13, 14, 16, 18, 20, 21, 27, 32, 6, 0, 0, 0, 0, 0, 0, 1];
        return sizes[type];
    }

    /// <summary>Fills a fixed header or frame body, preserving source exceptions and cancellation.</summary>
    /// <param name="input">The borrowed original cursor.</param>
    /// <param name="buffer">The bounded destination, at most 60 bytes.</param>
    /// <param name="cancellationToken">Cancels each short read and completion.</param>
    /// <returns>False for premature EOF; true when the entire requested range was read.</returns>
    private static bool ReadBlock(Stream input, Span<byte> buffer, CancellationToken cancellationToken)
    {
        while (!buffer.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return false;
            }
            buffer = buffer[read..];
        }
        cancellationToken.ThrowIfCancellationRequested();
        return true;
    }
}
