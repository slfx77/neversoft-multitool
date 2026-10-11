using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>Preserves NMT's PCM16 writer contract while delegating exact RIFF serialization to Shared.</summary>
public static class WavWriter
{
    /// <summary>Writes a PCM16 RIFF header for a caller streaming exactly this many frames.</summary>
    /// <param name="destination">Borrowed writable stream, appended and flushed but left open.</param>
    /// <param name="sampleRate">Positive samples per second.</param>
    /// <param name="channels">Positive channel count whose PCM16 alignment fits the WAV field.</param>
    /// <param name="sampleFrames">Nonnegative number of complete frames, bounded by RIFF length.</param>
    /// <exception cref="ArgumentNullException">The destination is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The format or frame extent cannot be represented.</exception>
    /// <exception cref="ArgumentException">The destination is not writable.</exception>
    /// <exception cref="IOException">The destination rejects a write or flush.</exception>
    /// <remarks>Does not read or seek the borrowed destination, allocate sample storage, or add a cancellation boundary.</remarks>
    internal static void WritePcm16Header(Stream destination, int sampleRate, int channels, long sampleFrames)
    {
        WaveExporter.WritePcm16Header(destination, sampleRate, channels, sampleFrames);
    }

    /// <summary>Writes exact interleaved PCM16 data and optional inclusive sampler-loop metadata to a WAV file.</summary>
    /// <param name="outputPath">Destination overwritten after preflight; missing parent directories are created.</param>
    /// <param name="sampleRate">Positive samples per second.</param>
    /// <param name="channels">Positive number of channels in each complete frame.</param>
    /// <param name="samples">Borrowed signed sample array, left unchanged.</param>
    /// <param name="loop">Optional original forward-loop bounds and repeat count.</param>
    /// <exception cref="ArgumentNullException">Samples or the output path are null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Positive format values or WAV field widths are invalid.</exception>
    /// <exception cref="ArgumentException">The path, complete-frame count, payload byte limit or loop bounds are invalid.</exception>
    /// <exception cref="IOException">Opening, writing, flushing or closing the owned destination fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The destination cannot be accessed.</exception>
    /// <remarks>
    ///     Retains validation order, exact integer samples, loop fields, the existing byte-payload limit and direct
    ///     overwrite/partial-output policy. Shared writes at most 64 KiB per sample block, eliminating the second
    ///     whole-PCM byte array; the caller still owns its decoded samples. Existing staged callers retain publication
    ///     ownership, and this synchronous method adds no cancellation or decoder behavior.
    /// </remarks>
    public static void WritePcm16(string outputPath, int sampleRate, int channels, short[] samples,
        Pcm16WavLoop? loop = null)
    {
        Pcm16WaveLoop? sharedLoop = loop is { } value
            ? new Pcm16WaveLoop(value.StartSampleFrame, value.EndSampleFrameInclusive, value.PlayCount)
            : null;
        WaveExporter.WritePcm16(outputPath, sampleRate, channels, samples, sharedLoop);
    }
}
