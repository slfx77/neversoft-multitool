using NeversoftMultitool.Core.Formats.Audio.Gba;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Executes the common GUI/CLI audio routes without owning discovery, output planning or source lifetime.</summary>
internal sealed class AudioConversionOperation : IExecutableOperation<AudioConversionRequest, AudioConvertResult>
{
    /// <summary>Converts one captured input through existing prepared decoders and supported streamed source routes.</summary>
    /// <param name="request">The original source, resolved interpretation, effective options and preflighted destination.</param>
    /// <param name="cancellationToken">The caller's existing job token, passed unchanged to cancellable decoders.</param>
    /// <returns>The decoder result after conversion and any owned ordinary-audio cursor retirement have completed.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels opening or a cancellable decoder.</exception>
    /// <remarks>The caller retains the source and its lease. Unprepared WAV/WMA and archive or renamed VID/AT3 routes own
    /// only their conversion cursors. Archived FSB3 and THAW XMA banks reuse their strict stream parsers; DEE/SMO carriers use
    /// one bounded process input. Archived PMF uses its existing stream demuxer. Unprepared Xbox PCM uses bounded
    /// complete ADPCM blocks; unprepared SND preserves decoder state across bounded nibble windows, and unprepared XA
    /// preserves complete header admission and per-channel predictor history across bounded sound-group windows.
    /// Unprepared NDS waves use fixed encoded/PCM windows, preserving content dispatch, channel blocks and codec resets.
    /// Prepared VAG/KVAG arrays use the same bounded converters with this operation's token. Other prepared
    /// payloads and physical routes retain their existing boundaries.</remarks>
    public async Task<AudioConvertResult> ExecuteAsync(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Payload is null && request.AudioFormat.Equals("WAV", StringComparison.OrdinalIgnoreCase))
        {
            return await StandardAudioFormatSupport.CopyWaveAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken).ConfigureAwait(false);
        }
        if (request.Payload is null && request.AudioFormat.Equals("WMA", StringComparison.OrdinalIgnoreCase))
        {
            return await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken).ConfigureAwait(false);
        }
        if (UsesAt3SourceRoute(request))
        {
            return await At3Decoder.ConvertSourceAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        if (UsesVidSourceRoute(request))
        {
            return await Vid1AudioExtractor.ConvertToWavAsync(request.Source, request.OutputStem,
                request.OutputDirectory, trackIndex: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (UsesBinkSourceRoute(request))
        {
            return await ConvertBinkSourceAsync(request, cancellationToken).ConfigureAwait(false);
        }

        return Convert(request, cancellationToken);
    }

    /// <summary>Runs the same decoder implementation directly for existing synchronous GUI workers and CLI callers.</summary>
    /// <param name="request">The captured source, format, effective options and preflighted destination.</param>
    /// <param name="cancellationToken">The original job token.</param>
    /// <returns>The decoder result after any selected source-based audio path has completed.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The job is canceled before reading or during supported decoding.</exception>
    /// <remarks>This compatibility bridge is for existing CLI callers and background GUI workers, not the UI thread.
    /// The bounded source-based implementations await with no synchronization-context capture.</remarks>
    internal static AudioConvertResult Execute(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Payload is null && request.AudioFormat.Equals("WAV", StringComparison.OrdinalIgnoreCase))
        {
            return StandardAudioFormatSupport.CopyWaveAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken).GetAwaiter().GetResult();
        }
        if (request.Payload is null && request.AudioFormat.Equals("WMA", StringComparison.OrdinalIgnoreCase))
        {
            return StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken).GetAwaiter().GetResult();
        }
        if (UsesAt3SourceRoute(request))
        {
            return At3Decoder.ConvertSourceAsync(request.Source, request.OutputStem,
                request.OutputDirectory, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        }
        if (UsesVidSourceRoute(request))
        {
            return Vid1AudioExtractor.ConvertToWavAsync(request.Source, request.OutputStem,
                request.OutputDirectory, trackIndex: null, cancellationToken: cancellationToken).GetAwaiter().GetResult();
        }

        if (UsesBinkSourceRoute(request))
        {
            return ConvertBinkSourceAsync(request, cancellationToken).GetAwaiter().GetResult();
        }

        return Convert(request, cancellationToken);
    }

    /// <summary>Retains prepared bytes and same-stem physical AT3 while streaming the previous byte fallback.</summary>
    /// <param name="request">The admitted original source, format and output plan.</param>
    /// <returns>Whether an unprepared ATRAC source would otherwise require a complete encoded array.</returns>
    private static bool UsesAt3SourceRoute(AudioConversionRequest request)
    {
        return request.Payload is null && request.AudioFormat == "AT3"
            && (request.Source.FileSystemPath is not { } path
                || !request.OutputStem.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal));
    }

    /// <summary>Selects only unprepared archived DEE/SMO carriers, preserving physical and prepared-byte routes.</summary>
    /// <param name="request">The admitted source and resolved format.</param>
    /// <returns>Whether the prior fallback would materialize the complete archived carrier.</returns>
    private static bool UsesBinkSourceRoute(AudioConversionRequest request)
    {
        return request.Payload is null && request.Source.FileSystemPath is null
            && request.AudioFormat is "DEE" or "SMO";
    }

    /// <summary>Dispatches an admitted archived Bink carrier without reopening or owning the asset source.</summary>
    /// <param name="request">The captured source, exact format and planned destination.</param>
    /// <param name="cancellationToken">The existing operation token.</param>
    /// <returns>The source converter's asynchronous preparation and strict decoder result.</returns>
    private static Task<AudioConvertResult> ConvertBinkSourceAsync(AudioConversionRequest request,
        CancellationToken cancellationToken)
    {
        return request.AudioFormat == "DEE"
            ? Thps4PcDeeAudio.ConvertSourceAsync(request.Source, request.OutputStem, request.OutputDirectory,
                cancellationToken: cancellationToken)
            : Thps4PcSmoAudio.ConvertSourceAsync(request.Source, request.OutputStem, request.OutputDirectory,
                cancellationToken: cancellationToken);
    }

    /// <summary>Selects the source route while preserving prepared bytes and the existing same-stem physical VID boundary.</summary>
    /// <param name="request">The captured source, interpretation and planned stem.</param>
    /// <returns>Whether VID would otherwise require a complete buffered input before conversion.</returns>
    private static bool UsesVidSourceRoute(AudioConversionRequest request)
    {
        return request.Payload is null && request.AudioFormat == "VID"
            && (request.Source.FileSystemPath is not { } path
                || !request.OutputStem.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal));
    }

    /// <summary>Preserves selected bank/channel, source-aware synthesis and physical stream routes before whole-payload fallback.</summary>
    /// <param name="request">The captured interpretation, optional native sample/channel identity, source and prepared payload.</param>
    /// <param name="cancellationToken">Cancels source preparation and supported decoders.</param>
    /// <returns>The decoder result or selected-sample success/count; source failures retain the caller's existing boundary.</returns>
    private static AudioConvertResult Convert(AudioConversionRequest request, CancellationToken cancellationToken)
    {
        var source = request.Source;
        var output = request.OutputDirectory;
        var stem = request.OutputStem;
        if (request.BankSampleIndex is { } sampleIndex && (request.AudioFormat is "VAB" or "KAT" or "XA"))
        {
            return ConvertBankSample(request, sampleIndex, cancellationToken);
        }

        if (request.BankSampleIndex is { } encodedSampleIndex && (request.AudioFormat is "FSB3" or "THAW XMA"))
        {
            return ConvertEncodedBankSample(request, encodedSampleIndex, cancellationToken);
        }

        switch (request.AudioFormat)
        {
            case "GAX":
                return GbaGaxConversion.Convert(request, cancellationToken);
            case "SMAF":
                return SmafAudio.ConvertToWav(source, stem, output, cancellationToken);
            case "MIDI":
                return MidiAudio.ConvertToWav(source, stem, output, request.MidiOptions,
                    request.MidiSequenceIndex, cancellationToken);
            case "DSP":
                return request.Payload is { } dsp
                    ? WiiDspAudio.ConvertToWav(dsp, stem, output, cancellationToken)
                    : WiiDspAudio.ConvertToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat is "SWAV" or "STRM" or "HWAS")
        {
            return NdsAudioDecoder.ConvertNdsSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "PCM")
        {
            return XboxPcmDecoder.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "SND")
        {
            return Thug2PcSndDecoder.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "VAG")
        {
            return request.RequireCompleteVagInput
                ? VagDecoder.ConvertCompleteSourceToWav(source, stem, output, request.SampleRate, cancellationToken)
                : VagDecoder.ConvertSourceToWav(source, stem, output, request.SampleRate, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "KVAG")
        {
            return KvagAudio.ConvertSourceToWav(source, stem, output, request.SampleRate, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "XA")
        {
            return XaDecoder.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && source.FileSystemPath is { } path
            && ConvertPhysical(request, path, cancellationToken) is { } physical)
        {
            return physical;
        }

        if (request.Payload is null && request.AudioFormat == "FSB3")
        {
            return Fsb3AudioBank.ConvertToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "THAW XMA")
        {
            return ThawXmaBank.ConvertSourceToWav(source, request.FileName, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "ADX")
        {
            return AdxDecoder.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "KAT")
        {
            return KatExtractor.ExtractSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "VAB")
        {
            return VabExtractor.ExtractSourceToWav(source, stem, output, request.SampleRate, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "PMF")
        {
            return PsmfAudioExtractor.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "PSS")
        {
            return PssAudioExtractor.ConvertSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat is "PS3 MP3" or "PS3 FSB3" or "XMA1" or "Late platform")
        {
            return LatePlatformAudio.ConvertSourceToWav(source, request.FileName, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "AMR")
        {
            return MobileAudioFormatSupport.ConvertAmrSourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "MP3")
        {
            return MobileAudioFormatSupport.ConvertMp3SourceToWav(source, stem, output, cancellationToken);
        }

        if (request.Payload is null && request.AudioFormat == "OGG")
        {
            return MobileAudioFormatSupport.ConvertOggSourceToWav(source, stem, output, cancellationToken);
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
            return KvagAudio.ConvertToWav(data, stem, output, request.SampleRate, cancellationToken);
        }

        return MobileAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output, cancellationToken)
            ?? HandheldAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output, cancellationToken)
            ?? StandardAudioFormatSupport.ConvertToWav(request.AudioFormat, data, stem, output)
            ?? ConvertPayload(request, data, cancellationToken);
    }

    /// <summary>Converts one raw bank sample or native XA channel through its original byte or source helper.</summary>
    /// <param name="request">The borrowed bank, unchanged output plan and VAB-only rate override.</param>
    /// <param name="sampleIndex">The original one-based VAB index, zero-based KAT index, or exact XA channel number.</param>
    /// <param name="cancellationToken">Cancels admission, source preparation and the original decoding boundaries.</param>
    /// <returns>Success with one sample for a returned path, or false with zero samples and no new error text for null.</returns>
    /// <exception cref="ArgumentException">The existing XA PCM limit is exceeded, or the private format is unsupported.</exception>
    /// <exception cref="OperationCanceledException">The caller's request is canceled.</exception>
    /// <exception cref="IOException">Original source access, selected XA output, or retained-input retirement fails.</exception>
    /// <remarks>
    ///     Prepared payloads retain precedence without source access. Their existing byte decoders retain their
    ///     result and failure policy with cancellation checks before and after the call. Source helpers retain
    ///     bounded input preparation and exact retirement exceptions; neither route transfers the caller's source lease.
    ///     XA uses its native channel identity and preserves propagated output failures rather than normalizing them.
    /// </remarks>
    private static AudioConvertResult ConvertBankSample(AudioConversionRequest request, int sampleIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = request.AudioFormat switch
        {
            "VAB" when request.Payload is { } vab => VabExtractor.ExtractSingleToWav(
                vab, request.OutputStem, sampleIndex, request.OutputDirectory, request.SampleRate),
            "VAB" => VabExtractor.ExtractSingleSourceToWav(request.Source, request.OutputStem, sampleIndex,
                request.OutputDirectory, request.SampleRate, cancellationToken),
            "KAT" when request.Payload is { } kat => KatExtractor.ExtractSingleToWav(
                kat, request.OutputStem, sampleIndex, request.OutputDirectory),
            "KAT" => KatExtractor.ExtractSingleSourceToWav(request.Source, request.OutputStem, sampleIndex,
                request.OutputDirectory, cancellationToken),
            "XA" when request.Payload is { } xa => XaExtractor.ExtractChannelToWav(
                xa, request.OutputStem, sampleIndex, request.OutputDirectory),
            "XA" => XaExtractor.ExtractChannelToWav(request.Source, request.OutputStem, sampleIndex,
                request.OutputDirectory, cancellationToken),
            _ => throw new ArgumentException("Selected audio conversion requires VAB, KAT or XA.", nameof(request))
        };
        cancellationToken.ThrowIfCancellationRequested();
        return new AudioConvertResult { Success = path is not null, SamplesWritten = path is not null ? 1 : 0 };
    }

    /// <summary>Converts one FSB3 or THAW XMA sample through its existing prepared, physical or source helper.</summary>
    /// <param name="request">The borrowed bank, original companion identity and planned destination.</param>
    /// <param name="sampleIndex">The original zero-based sample ordinal, not its sorted physical offset.</param>
    /// <param name="cancellationToken">The original preview or conversion token passed unchanged to the helper.</param>
    /// <returns>The exact published path with one written sample, or false with zero samples and no path for null.</returns>
    /// <exception cref="ArgumentException">The original THAW source filename is blank, or the private format is unsupported.</exception>
    /// <exception cref="OperationCanceledException">Admission, companion preparation or conversion is canceled.</exception>
    /// <exception cref="IOException">Original source access, companion reading or owned-input retirement fails.</exception>
    /// <remarks>Prepared bytes take precedence over physical paths. Unprepared physical helpers retain their filename-derived
    /// bank stems; source and prepared helpers retain the planned stem. THAW companion lookup always uses the original
    /// filename. Helper path/null results and retained-input exceptions pass through without a new post-call cancellation
    /// check, and the caller continues to own its source and lease. Whole-bank conversion is unchanged.</remarks>
    private static AudioConvertResult ConvertEncodedBankSample(AudioConversionRequest request, int sampleIndex,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? path;
        if (request.AudioFormat == "FSB3")
        {
            if (request.Payload is { } payload)
            {
                path = Fsb3AudioBank.ConvertSingleToWav(payload, request.OutputStem, sampleIndex,
                    request.OutputDirectory, cancellationToken);
            }
            else if (request.Source.FileSystemPath is { } physicalPath)
            {
                path = Fsb3AudioBank.ConvertSingleToWav(physicalPath, sampleIndex, request.OutputDirectory,
                    cancellationToken);
            }
            else
            {
                path = Fsb3AudioBank.ConvertSingleToWav(request.Source, request.OutputStem, sampleIndex,
                    request.OutputDirectory, cancellationToken);
            }
        }
        else if (request.AudioFormat == "THAW XMA")
        {
            if (request.Payload is { } payload)
            {
                var indexData = request.Source.TryReadCompanion(ThawXmaBank.GetCompanionIndexName(request.FileName));
                cancellationToken.ThrowIfCancellationRequested();
                path = indexData is null
                    ? null
                    : ThawXmaBank.ConvertSingleToWav(payload, indexData, request.OutputStem, sampleIndex,
                        request.OutputDirectory, cancellationToken);
            }
            else if (request.Source.FileSystemPath is { } physicalPath)
            {
                path = ThawXmaBank.ConvertSingleToWav(physicalPath, sampleIndex, request.OutputDirectory,
                    cancellationToken);
            }
            else
            {
                path = ThawXmaBank.ConvertSingleSourceToWav(request.Source, request.FileName, request.OutputStem,
                    sampleIndex, request.OutputDirectory, cancellationToken);
            }
        }
        else
        {
            throw new ArgumentException("Selected encoded-bank conversion requires FSB3 or THAW XMA.", nameof(request));
        }
        return new AudioConvertResult
        {
            Success = path is not null,
            SamplesWritten = path is not null ? 1 : 0,
            OutputPath = path
        };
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
            "ADX" => AdxDecoder.ConvertPhysicalToWav(path, output, cancellationToken),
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
            "ADX" => AdxDecoder.ConvertToWav(data, stem, output, request.Source.FileSystemPath, cancellationToken),
            "XA" => XaDecoder.ConvertToWav(data, stem, output),
            "VAB" => VabExtractor.ExtractToWav(data, stem, output, request.SampleRate),
            "VAG" => VagDecoder.ConvertToWav(data, stem, output, request.SampleRate, cancellationToken),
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
