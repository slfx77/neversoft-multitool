using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Executes the common GUI/CLI audio routes without owning discovery, output planning or source lifetime.</summary>
internal sealed class AudioConversionOperation : IExecutableOperation<AudioConversionRequest, AudioConvertResult>
{
    /// <summary>Converts one captured input synchronously, retaining existing decoder results and exception boundaries.</summary>
    /// <param name="request">The original source, resolved interpretation, effective options and preflighted destination.</param>
    /// <param name="cancellationToken">The caller's existing job token, passed unchanged to cancellable decoders.</param>
    /// <returns>A completed task containing the unchanged decoder result, including partial-output counts and notices.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels opening or a cancellable decoder.</exception>
    /// <remarks>Callers retain batch MIDI/SMAF/OTA preflight and their existing failure reporting. No resources are disposed here.</remarks>
    public Task<AudioConvertResult> ExecuteAsync(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Execute(request, cancellationToken));

    /// <summary>Runs the same decoder implementation directly for existing synchronous GUI workers and CLI callers.</summary>
    /// <param name="request">The captured source, format, effective options and preflighted destination.</param>
    /// <param name="cancellationToken">The original job token.</param>
    /// <returns>The unchanged decoder result without adding an asynchronous blocking bridge.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The job is canceled before reading or during supported decoding.</exception>
    internal static AudioConvertResult Execute(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        return Convert(request, cancellationToken);
    }

    /// <summary>Preserves source-aware synthesis and physical stream routes before considering a byte payload.</summary>
    /// <param name="request">The captured interpretation and source.</param>
    /// <param name="cancellationToken">Cancels source preparation and supported decoders.</param>
    /// <returns>The original decoder result; source-read failures propagate to the caller's existing boundary.</returns>
    private static AudioConvertResult Convert(AudioConversionRequest request, CancellationToken cancellationToken)
    {
        var source = request.Source;
        var output = request.OutputDirectory;
        var stem = request.OutputStem;
        switch (request.AudioFormat)
        {
            case "SMAF":
                return SmafAudio.ConvertToWav(source, stem, output, cancellationToken);
            case "MIDI":
                return MidiAudio.ConvertToWav(source, stem, output, request.MidiOptions, token: cancellationToken);
            case "DSP":
                return request.Payload is { } dsp
                    ? WiiDspAudio.ConvertToWav(dsp, stem, output, cancellationToken)
                    : WiiDspAudio.ConvertToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && source.FileSystemPath is { } path
            && ConvertPhysical(request, path, cancellationToken) is { } physical)
        {
            return physical;
        }

        var data = request.Payload ?? source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        if (request.AudioFormat == "THAW XMA")
        {
            var indexData = source.TryReadCompanion(ThawXmaBank.GetCompanionIndexName(request.FileName));
            cancellationToken.ThrowIfCancellationRequested();
            return indexData is null
                ? new AudioConvertResult { Skipped = true, ErrorMessage = "Matching XMA .dat index not found" }
                : ThawXmaBank.ConvertToWav(data, indexData, stem, output, cancellationToken);
        }

        if (request.AudioFormat == "KVAG")
        {
            return KvagAudio.ConvertToWav(data, stem, output, request.SampleRate);
        }

        return MobileAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output)
            ?? HandheldAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output, cancellationToken)
            ?? StandardAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output)
            ?? ConvertPayload(request, data, cancellationToken);
    }

    /// <summary>Keeps physical streaming and legacy filename-derived overloads when no prepared bytes were supplied.</summary>
    /// <param name="request">The caller's original filename and planned output.</param>
    /// <param name="path">The source's physical path, never an output or a reconstructed archive path.</param>
    /// <param name="cancellationToken">Cancels decoders that already support cancellation.</param>
    /// <returns>The physical result, or null when conversion needs the byte route with an explicit stem.</returns>
    private static AudioConvertResult? ConvertPhysical(AudioConversionRequest request, string path,
        CancellationToken cancellationToken)
    {
        var output = request.OutputDirectory;
        var stem = request.OutputStem;
        switch (request.AudioFormat)
        {
            case "THAW XMA":
                return ThawXmaBank.ConvertToWav(path, stem, output, cancellationToken);
            case "FSB3":
                return Fsb3AudioBank.ConvertToWav(path, stem, output, cancellationToken);
            case "DEE":
                return Thps4PcDeeAudio.ConvertToWav(path, stem, output, cancellationToken);
            case "SMO":
                return Thps4PcSmoAudio.ConvertToWav(path, stem, output, cancellationToken);
            case "PMF":
                return PsmfAudioExtractor.ConvertToWav(path, stem, output, cancellationToken);
            case "PS3 MP3" or "PS3 FSB3" or "XMA1" or "Late platform":
                return LatePlatformAudio.ConvertToWav(path, stem, output, cancellationToken);
            case "SEQ":
                return SeqExtractor.ConvertToWav(path, output, stem, cancellationToken);
        }

        if (!stem.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal))
        {
            return null;
        }

        return request.AudioFormat switch
        {
            "ADX" => AdxDecoder.ConvertToWav(path, output),
            "XA" => XaDecoder.ConvertToWav(path, output),
            "VAB" => VabExtractor.ExtractToWav(path, output, request.SampleRate),
            "VAG" => VagDecoder.ConvertToWav(path, output, request.SampleRate),
            "PCM" => XboxPcmDecoder.ConvertToWav(path, output),
            "SWAV" or "STRM" or "HWAS" => NdsAudioDecoder.ConvertToWav(path, output),
            "SND" => Thug2PcSndDecoder.ConvertToWav(path, output),
            "PSS" => PssAudioExtractor.ConvertToWav(path, output),
            "VID" => Vid1AudioExtractor.ConvertToWav(path, output, trackIndex: null, cancellationToken: cancellationToken),
            "AT3" => At3Decoder.ConvertToWav(path, output, cancellationToken),
            "KAT" => KatExtractor.ExtractToWav(path, output),
            _ => null
        };
    }

    /// <summary>Converts the exact supplied payload while preserving its original source for companion resolution.</summary>
    /// <param name="request">The resolved format, effective rate and planned destination.</param>
    /// <param name="data">Input bytes already read exactly once by discovery or execution.</param>
    /// <param name="cancellationToken">The original cancellation token for supported decoder routes.</param>
    /// <returns>The decoder result, or the existing unsupported-format failure.</returns>
    private static AudioConvertResult ConvertPayload(AudioConversionRequest request, byte[] data,
        CancellationToken cancellationToken)
    {
        var stem = request.OutputStem;
        var output = request.OutputDirectory;
        return request.AudioFormat switch
        {
            "Zodiac SFX" => ZodiacSoundBank.ConvertToWav(data, stem, output),
            "ADX" => AdxDecoder.ConvertToWav(data, stem, output),
            "XA" => XaDecoder.ConvertToWav(data, stem, output),
            "VAB" => VabExtractor.ExtractToWav(data, stem, output, request.SampleRate),
            "VAG" => VagDecoder.ConvertToWav(data, stem, output, request.SampleRate),
            "PCM" => XboxPcmDecoder.ConvertToWav(data, stem, output),
            "SND" => Thug2PcSndDecoder.ConvertToWav(data, stem, output),
            "DEE" => Thps4PcDeeAudio.ConvertToWav(data, stem, output, cancellationToken),
            "SMO" => Thps4PcSmoAudio.ConvertToWav(data, stem, output, cancellationToken),
            "PS3 MP3" or "PS3 FSB3" or "XMA1" or "Late platform" =>
                LatePlatformAudio.ConvertToWav(data, request.FileName, stem, output, cancellationToken),
            "PSS" => PssAudioExtractor.ConvertToWav(data, stem, output),
            "PMF" => PsmfAudioExtractor.ConvertToWav(data, stem, output, cancellationToken),
            "VID" => Vid1AudioExtractor.ConvertToWav(data, stem, output, trackIndex: null, cancellationToken: cancellationToken),
            "FSB3" => Fsb3AudioBank.ConvertToWav(data, stem, output, cancellationToken),
            "KAT" => KatExtractor.ExtractToWav(data, stem, output),
            "SEQ" => SeqExtractor.ConvertToWav(request.Source, data, stem, output, cancellationToken),
            _ => new AudioConvertResult { ErrorMessage = "Unknown format" }
        };
    }
}
