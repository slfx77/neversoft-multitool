namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Strict reader and WAV converter for THPS4 PC's <c>Snd*.dee</c> audio
///     carriers. DEE is not a sidecar or an index: every measured file is a
///     complete BIKi container with a 4x4 placeholder video and one Bink-DCT
///     audio track.
/// </summary>
public static class Thps4PcDeeAudio
{
    /// <summary>Probes the original loose carrier without reading its complete compressed payload into memory.</summary>
    /// <param name="inputPath">The original physical carrier path.</param>
    /// <param name="cancellationToken">Cancels opening, metadata reads and source retirement admission.</param>
    /// <returns>Authored metadata, or null for malformed, oversized or unreadable input under the existing path policy.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels the probe.</exception>
    public static Thps4PcDeeAudioProbeResult? Probe(
        string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var probe = ProbeSource(new FileSystemAssetSource(inputPath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return probe;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Retains the existing complete-byte strict carrier admission without copying the supplied span.</summary>
    /// <param name="data">The complete original carrier bytes.</param>
    /// <returns>The original metadata, or null for malformed or foreign carrier profiles.</returns>
    public static Thps4PcDeeAudioProbeResult? Probe(ReadOnlySpan<byte> data)
    {
        return Map(BinkAudioCarrier.Probe(data, BinkAudioCarrierProfile.Thps4Dee));
    }

    /// <summary>Probes one borrowed asset through an owned cursor using the existing common audio input adapter.</summary>
    /// <param name="source">The asset retained by its caller, including any archive/source lease.</param>
    /// <param name="cancellationToken">Cancels input preparation, metadata reads and final admission.</param>
    /// <returns>Strict carrier metadata, or null for malformed input or an extent above Array.MaxLength.</returns>
    /// <exception cref="IOException">Original source access, bounded staging or owned cursor retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels preparation or probing.</exception>
    /// <remarks>Seekable inputs read bounded metadata and one final payload byte. Forward-only inputs use the existing
    /// Shared bounded seekable snapshot. Only the opened cursor and adapter resources retire; the asset owner remains
    /// borrowed. Source exceptions retain the existing AudioSourceInput identity and cleanup diagnostics.</remarks>
    internal static Thps4PcDeeAudioProbeResult? ProbeSource(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source,
            stream => Map(BinkAudioCarrier.Probe(stream, BinkAudioCarrierProfile.Thps4Dee, cancellationToken)),
            cancellationToken);
    }

    public static AudioConvertResult ConvertToWav(
        string inputPath, string outputDirectory, CancellationToken cancellationToken = default)
    {
        return ConvertToWav(
            inputPath,
            Path.GetFileNameWithoutExtension(inputPath),
            outputDirectory, cancellationToken);
    }

    public static AudioConvertResult ConvertToWav(
        string inputPath,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var probe = Probe(inputPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return probe == null
                ? NotThisFormat()
                : StrictFfmpegAudioConverter.ConvertPath(
                    inputPath,
                    outputStem,
                    outputDirectory,
                    probe.SampleRate,
                    probe.Channels,
                    "DEE", cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    public static AudioConvertResult ConvertToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        return ConvertToWav(data, outputStem, outputDirectory, null, cancellationToken);
    }

    internal static AudioConvertResult ConvertToWav(
        byte[] data,
        string outputStem,
        string outputDirectory,
        AudioPcmTranscoder? transcoder,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        var probe = Probe(data);
        cancellationToken.ThrowIfCancellationRequested();
        return probe == null
            ? NotThisFormat()
            : StrictFfmpegAudioConverter.ConvertBytes(
                data,
                ".dee",
                outputStem,
                outputDirectory,
                probe.SampleRate,
                probe.Channels,
                "DEE",
                transcoder, cancellationToken);
    }

    /// <summary>Projects the common strict carrier metadata into the unchanged family result.</summary>
    /// <param name="info">The admitted carrier metadata, or null.</param>
    /// <returns>The existing family result with the same authored fields, or null.</returns>
    private static Thps4PcDeeAudioProbeResult? Map(BinkAudioCarrierInfo? info)
    {
        return info == null
            ? null
            : new Thps4PcDeeAudioProbeResult(
                info.SampleRate,
                info.Channels,
                info.FrameCount,
                info.DurationSeconds,
                info.LargestFrameSize,
                info.MaximumDecodedAudioSize);
    }

    private static AudioConvertResult NotThisFormat()
    {
        return new AudioConvertResult
        {
            Skipped = true,
            ErrorMessage = "Not an exact THPS4 PC BIKi DEE audio carrier"
        };
    }
}
