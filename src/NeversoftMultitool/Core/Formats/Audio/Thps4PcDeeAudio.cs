namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Metadata for one THPS4-PC <c>Snd*.dee</c> Bink-DCT sound.</summary>
public sealed record Thps4PcDeeAudioProbeResult(
    int SampleRate,
    int Channels,
    uint FrameCount,
    double DurationSeconds,
    uint LargestFrameSize,
    uint MaximumDecodedAudioSize);

/// <summary>
///     Strict reader and WAV converter for THPS4 PC's <c>Snd*.dee</c> audio
///     carriers. DEE is not a sidecar or an index: every measured file is a
///     complete BIKi container with a 4x4 placeholder video and one Bink-DCT
///     audio track.
/// </summary>
public static class Thps4PcDeeAudio
{
    public static Thps4PcDeeAudioProbeResult? Probe(
        string inputPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var probe = Probe(File.ReadAllBytesAsync(inputPath, cancellationToken).GetAwaiter().GetResult());
            cancellationToken.ThrowIfCancellationRequested();
            return probe;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public static Thps4PcDeeAudioProbeResult? Probe(ReadOnlySpan<byte> data)
    {
        return Map(BinkAudioCarrier.Probe(data, BinkAudioCarrierProfile.Thps4Dee));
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
