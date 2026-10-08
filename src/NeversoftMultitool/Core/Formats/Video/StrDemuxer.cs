namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Demuxes standard and RIFF/CDXA STR data through the single streaming sector implementation.</summary>
/// <remarks>The byte-array API retains existing ownership, completion, timing and malformed-layout fallback rules.
/// Portable poster readers use the same parser with explicit dimension and compressed-frame admission limits.</remarks>
public static class StrDemuxer
{
    /// <summary>Checks aligned sector layout and existing video markers within the first sixteen sectors.</summary>
    /// <param name="data">The complete borrowed input bytes.</param><returns>Whether the recognized layout contains video markers.</returns>
    public static bool IsStrFile(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        return new StrStreamReader(input, posterProfile: false).IsStrFile();
    }

    /// <summary>Enumerates complete frames, preserving first dimensions, duplicate-last-wins chunks and signed frame IDs.</summary>
    /// <param name="data">Borrowed input; unsupported alignment retains the existing complete raw-sector prefix fallback.</param>
    /// <returns>Independently owned compressed frames in their existing group order.</returns>
    public static IEnumerable<StrFrame> EnumerateFrames(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        var reader = new StrStreamReader(input, posterProfile: false);
        while (reader.ReadNextFrame() is { } frame) yield return frame;
    }

    /// <summary>Copies complete normalized audio sectors for the existing XA decoder pipeline.</summary>
    /// <param name="data">Borrowed complete input.</param><returns>An independently owned audio-sector array.</returns>
    public static byte[] ExtractAudioSectors(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        return new StrStreamReader(input, posterProfile: false).ExtractAudioSectors();
    }

    /// <summary>Counts complete frame groups using header metadata without copying compressed payloads.</summary>
    /// <param name="data">Borrowed complete input.</param><returns>The complete nonnegative frame count.</returns>
    public static int CountFrames(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        return checked((int)new StrStreamReader(input, posterProfile: false).CountFrames());
    }

    /// <summary>Checks for the existing audio submode bit in normalized sectors.</summary>
    /// <param name="data">Borrowed complete input.</param><returns>Whether any audio sector exists.</returns>
    public static bool HasAudio(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        return new StrStreamReader(input, posterProfile: false).HasAudio();
    }

    /// <summary>Calculates the existing first-frame interleaving rate using 150 sectors per second.</summary>
    /// <param name="data">Borrowed complete input.</param><returns>The inferred rate, or the existing 15 fps fallback.</returns>
    public static double GetFrameRate(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        return new StrStreamReader(input, posterProfile: false).GetFrameRate();
    }

    /// <summary>A single independently assembled video frame; retained as a nested type for API compatibility.</summary>
    public sealed class StrFrame
    {
        /// <summary>The nonnegative signed frame identifier from the source group.</summary>
        public required int FrameNumber { get; init; }
        /// <summary>The first recognized sector's width.</summary>
        public required int Width { get; init; }
        /// <summary>The first recognized sector's height.</summary>
        public required int Height { get; init; }
        /// <summary>The unsigned quantization value stored at bytes four and five of the assembled payload.</summary>
        public required int QuantizationScale { get; init; }
        /// <summary>Complete allocated sector pieces in ascending chunk-index order, including allocation padding.</summary>
        public required byte[] Data { get; init; }
    }
}
