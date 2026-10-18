using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Reads the duration of the decoded timeline represented by one Audio-tab
///     parent row. Sound banks intentionally return no aggregate duration: their
///     samples are independent timelines.
/// </summary>
public static class AudioDurationProbe
{
    private const int XaSoundGroupSize = 128;
    private const int XaRawFramesPerGroup = 4 * 28;
    private const int XaRawSampleRate = 37800;

    /// <summary>Reads the established format-specific timeline duration from borrowed encoded bytes.</summary>
    /// <param name="audioFormat">The invariant audio format identifier used by existing dispatch.</param>
    /// <param name="data">The original caller-owned encoded payload, which remains unchanged.</param>
    /// <returns>The known duration in seconds, or null for unsupported, malformed or indeterminate metadata.</returns>
    /// <remarks>Ordinary decoder failures become unknown duration. A marked input-retirement failure propagates
    /// with its exact owner for caller-managed cleanup before source release; it is never reduced to null.</remarks>
    public static double? Probe(string audioFormat, byte[] data)
    {
        try
        {
            return audioFormat.ToUpperInvariant() switch
            {
                "ADX" => AdxDecoder.Probe(data)?.DurationSeconds,
                "XA" => ProbeXa(data),
                "VAG" => VagDecoder.Probe(data)?.DurationSeconds,
                "KVAG" or "OGG" or "AMR" or "MP3" or "OTA" or "MIDI" or "SMAF" => MobileAudioFormatSupport.Probe(data)
                    ?.DurationSeconds,
                "PCM" => XboxPcmDecoder.Probe(data)?.DurationSeconds,
                "SWAV" or "STRM" or "HWAS" => NdsAudioDecoder.Probe(data)?.DurationSeconds,
                "DSP" => WiiDspAudio.Probe(data)?.DurationSeconds,
                "AT3" => ProbeAt3(data),
                "WAV" => StandardAudioFormatSupport.ProbeWave(data)?.DurationSeconds,
                "WMA" => StandardAudioFormatSupport.ProbeWindowsMediaAudio(data)?.DurationSeconds,
                "DEE" => Thps4PcDeeAudio.Probe(data)?.DurationSeconds,
                "SMO" => Thps4PcSmoAudio.Probe(data)?.DurationSeconds,
                "PS3 MP3" => LatePlatformAudio.ProbeMpegLayer3(data)?.DurationSeconds,
                "PS3 FSB3" => LatePlatformAudio.ProbePs3Fsb3(data)?.DurationSeconds,
                "XMA1" => LatePlatformAudio.ProbeXma1(data)?.DurationSeconds,
                "SND" => Thug2PcSndDecoder.Probe(data)?.DurationSeconds,
                "PSS" => PssAudioExtractor.Probe(data)?.DurationSeconds,
                "PMF" => ProjectPmfDuration(PsmfAudioExtractor.Probe(data)),
                "VID" => ProjectVidDuration(Vid1AudioExtractor.ProbeTracks(data)),
                "SEQ" => ProbeSeq(data),
                _ => null
            };
        }
        catch (Exception error) when (!AudioProcessRetirement.HasRetirement(error))
        {
            return null;
        }
    }

    /// <summary>Reads the authored ATRAC3+ fact duration without allocating the complete encoded source.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, any forward-input snapshot and bounded RIFF metadata reads.</param>
    /// <returns>The existing fact-frame duration, or null for another codec or ordinary malformed metadata.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original source access, snapshot storage or owned-input retirement fails.</exception>
    /// <remarks>Seekable inputs read only bounded chunk prefixes. Forward-only inputs use the existing Shared
    /// seekable snapshot, retaining O(input size) temporary disk and bounded preparation memory. Ordinary parser
    /// failures retain the byte probe's unknown-duration policy; the source observer restores original access
    /// failures even when their exception type is normally treated as malformed metadata. Owned cursors retire
    /// before return; failed retirement retains its retry owner and completed duration in the existing diagnostics.</remarks>
    public static double? ProbeAt3(AssetSource source, CancellationToken cancellationToken = default)
    {
        return AudioSourceInput.Execute(source, stream =>
        {
            try
            {
                var playback = At3RiffPlaybackWindow.Read(stream, cancellationToken);
                return playback == null ? (double?)null : playback.FactSampleCount / (double)playback.SampleRate;
            }
            catch (Exception error) when (error is not OperationCanceledException
                                          && !AudioProcessRetirement.HasRetirement(error))
            {
                return null;
            }
        }, cancellationToken);
    }

    /// <summary>Reads selected first-stream PSS duration without a whole-container metadata array.</summary>
    /// <param name="source">The original borrowed occurrence protected by the caller's existing source lease.</param>
    /// <param name="cancellationToken">Cancels packet reads, selected ADS staging and channel counting.</param>
    /// <returns>The established duration in seconds, or null for ordinary malformed or unsupported metadata.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The source probe observes caller cancellation.</exception>
    /// <remarks>The readable cursor and selected ADS stage retire before return. Original source errors retain
    /// their identity; failed cleanup retains exact ordered owners that the caller must capture before releasing
    /// its source lease. This method never disposes the borrowed asset itself.</remarks>
    public static double? ProbePss(AssetSource source, CancellationToken cancellationToken = default)
        => PssAudioExtractor.ProbeSource(source, cancellationToken)?.DurationSeconds;

    /// <summary>Reads the original Xbox PCM duration through an owned cursor without a complete payload array.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels bounded header reads and any required forward-only extent verification.</param>
    /// <returns>The actual-clamped complete-block duration, or null when the original layout cannot establish it.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, inspection or extent verification is canceled.</exception>
    /// <exception cref="IOException">Original source access or owned-cursor retirement fails.</exception>
    public static double? ProbePcm(AssetSource source, CancellationToken cancellationToken = default)
    {
        return XboxPcmDecoder.ProbeSource(source, cancellationToken)?.DurationSeconds;
    }

    /// <summary>Reads THUG2 PC SND duration without a complete encoded payload array.</summary>
    /// <param name="source">The borrowed asset whose source and archive leases remain retained by the caller.</param>
    /// <param name="cancellationToken">Cancels header reads and any required bounded forward-input snapshot.</param>
    /// <returns>The existing duration including an authored odd sample count, or null for unsupported metadata.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or inspection is canceled.</exception>
    /// <exception cref="IOException">Original source access, snapshot storage or cursor retirement fails.</exception>
    public static double? ProbeSnd(AssetSource source, CancellationToken cancellationToken = default)
    {
        return Thug2PcSndDecoder.ProbeSource(source, cancellationToken)?.DurationSeconds;
    }

    /// <summary>Reads NDS stream duration from existing headers without a complete encoded or decoded payload.</summary>
    /// <param name="source">The borrowed original wave whose source or archive lease remains owned by the caller.</param>
    /// <param name="cancellationToken">Cancels opening, bounded metadata reads and any required forward snapshot.</param>
    /// <returns>The existing SWAV, STRM or HWAS duration, or null for foreign or malformed metadata.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <exception cref="IOException">Original input, snapshot storage or cursor retirement fails.</exception>
    public static double? ProbeNds(AssetSource source, CancellationToken cancellationToken = default)
    {
        return NdsAudioDecoder.ProbeSource(source, cancellationToken)?.DurationSeconds;
    }

    /// <summary>Reads the existing VAG or KVAG duration through an owned bounded source cursor.</summary>
    /// <param name="source">The borrowed original asset whose source lease remains owned by the caller.</param>
    /// <param name="cancellationToken">Cancels preparation and bounded metadata reads.</param>
    /// <returns>The same VAG, raw SPU, stereo estimate or KVAG duration, otherwise null.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or inspection is canceled.</exception>
    /// <exception cref="IOException">Original source access, snapshot storage or input retirement fails.</exception>
    /// <remarks>Ordinary metadata retains its existing partial-block rules; extensionless alignment admission is separate.</remarks>
    public static double? ProbeVag(AssetSource source, CancellationToken cancellationToken = default)
    {
        return VagDecoder.ProbeSource(source, cancellationToken)?.DurationSeconds;
    }

    /// <summary>Reads the existing longest positive VID1 language duration without buffering the complete asset.</summary>
    /// <param name="source">The borrowed asset whose source or archive lease remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels source preparation and the original track metadata scan.</param>
    /// <returns>The longest positive declared track duration, or null when no such duration is available.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or inspection is canceled.</exception>
    /// <exception cref="IOException">Source access, temporary storage or owned-cursor retirement fails.</exception>
    public static double? ProbeVid(AssetSource source, CancellationToken cancellationToken = default)
    {
        return ProjectVidDuration(Vid1AudioExtractor.ProbeTracks(source, cancellationToken));
    }

    /// <summary>Projects the original nullable PMF soundtrack duration from an owned source cursor.</summary>
    /// <param name="source">The borrowed original asset whose source lease remains held by the caller.</param>
    /// <param name="cancellationToken">Cancels preparation and the unchanged strict PMF metadata parser.</param>
    /// <returns>The original soundtrack duration, or null for malformed or video-only PMF input.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="OperationCanceledException">Opening, preparation or inspection is canceled.</exception>
    /// <exception cref="IOException">Source access, snapshot storage or owned-cursor retirement fails.</exception>
    public static double? ProbePmf(AssetSource source, CancellationToken cancellationToken = default)
    {
        return ProjectPmfDuration(PsmfAudioExtractor.ProbeSource(source, cancellationToken));
    }

    /// <summary>Preserves one duration policy across explicit PMF bytes and source-backed browsing.</summary>
    /// <param name="metadata">The original demux result, including a truthful video-only result.</param>
    /// <returns>The soundtrack duration only when the original metadata declares audio.</returns>
    private static double? ProjectPmfDuration(PsmfAudioProbeResult? metadata)
    {
        return metadata is { HasAudio: true } ? metadata.DurationSeconds : null;
    }

    /// <summary>Applies the same nullable longest-positive-duration policy to byte-based and source-based VID1 probes.</summary>
    /// <param name="tracks">Original language metadata from the existing VID1 probe.</param>
    /// <returns>The greatest positive duration, or null for empty tracks or unknown/nonpositive durations.</returns>
    private static double? ProjectVidDuration(IReadOnlyList<Vid1AudioExtractor.Vid1AudioProbeResult> tracks)
    {
        return tracks.Select(static track => track.DurationSeconds)
            .Where(static duration => duration is > 0)
            .DefaultIfEmpty()
            .Max();
    }

    /// <summary>Converts a decoded per-channel frame count to seconds.</summary>
    public static double? FromDecodedFrames(long? decodedFrameCount, int sampleRate)
    {
        return decodedFrameCount is > 0 && sampleRate > 0
            ? decodedFrameCount.Value / (double)sampleRate
            : null;
    }

    private static double? ProbeAt3(byte[] data)
    {
        using var stream = new MemoryStream(data, false);
        var playback = At3RiffPlaybackWindow.Read(stream);
        return playback == null ? null : playback.FactSampleCount / (double)playback.SampleRate;
    }

    /// <summary>
    ///     SEQ duration from the tempo map — cheap (no synthesis): walk the
    ///     event ticks, converting through each tempo change.
    /// </summary>
    private static double? ProbeSeq(byte[] data)
    {
        var seq = SeqFile.Parse(data);
        if (seq == null || seq.Events.Count == 0)
        {
            return null;
        }

        var secondsPerTick = seq.InitialTempoMicroseconds / 1_000_000.0 / seq.Resolution;
        long lastTick = 0;
        var seconds = 0.0;
        foreach (var seqEvent in seq.Events)
        {
            seconds += (seqEvent.Tick - lastTick) * secondsPerTick;
            lastTick = seqEvent.Tick;
            if (seqEvent is { Type: SeqEventType.Tempo, Value: > 0 })
            {
                secondsPerTick = seqEvent.Value / 1_000_000.0 / seq.Resolution;
            }
        }

        return seconds;
    }

    private static double? ProbeXa(byte[] data)
    {
        return FromXaChannels(XaExtractor.EnumerateChannels(data), data.LongLength);
    }

    /// <summary>Applies the same parent timeline policy to byte-based and source-backed XA metadata.</summary>
    /// <param name="channels">Complete admitted channel descriptions, or an empty list for the raw fallback.</param>
    /// <param name="sourceLength">The complete source byte extent used by the original raw sound-group discriminator.</param>
    /// <returns>The longest channel duration, integral raw stereo duration, or null for unrecognized input.</returns>
    internal static double? FromXaChannels(IReadOnlyList<XaExtractor.XaChannelInfo> channels, long sourceLength)
    {
        if (channels.Count > 0)
        {
            return channels.Max(static channel => channel.DurationSeconds);
        }

        if (sourceLength < XaSoundGroupSize || sourceLength % XaSoundGroupSize != 0)
        {
            return null;
        }

        var frames = sourceLength / XaSoundGroupSize * XaRawFramesPerGroup;
        return frames / (double)XaRawSampleRate;
    }
}
