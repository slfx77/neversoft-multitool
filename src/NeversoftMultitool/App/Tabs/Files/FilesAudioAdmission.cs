// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Audio.Gba;

namespace NeversoftMultitool;

/// <summary>
///     Decides from its bytes whether a file with an audio name is audio, as the Audio view's scans decided it, and
///     makes the Audio view's row for it: format, notice and duration. A loose file passes the folder scan's checks (the
///     format probe of WAV, WMA, DS and other names), an archive entry the archive scan's (content probes for DEE, PMF,
///     the PS3 and Xbox 360 suffixes and the mobile formats). A GBC cart with the THPS3 ROM is its wave bank. An
///     unnamed file is a Wii DSP stream or a VAG or raw SPU-ADPCM stream, loose or in an archive, and a .dat in an
///     archive is the mobile sound its bytes show, as the archive scan admitted it.
/// </summary>
/// <remarks>Run on a worker while the file's lease is held.</remarks>
internal static class FilesAudioAdmission
{
    /// <summary>The row for an audio-named file, or null when its bytes are not audio the Audio view listed.</summary>
    /// <param name="fileName">The file's name without folders.</param>
    /// <param name="relativePath">The file's path in the tree, shown as its folder.</param>
    /// <param name="size">The file's length.</param>
    /// <param name="source">The file's bytes.</param>
    /// <param name="cueSheets">The SFX cue sheets of its folder that this bank owns, else empty.</param>
    /// <param name="refusal">Why the bytes are not such audio, or null.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The row, or null with <paramref name="refusal" />.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <exception cref="IOException">A read cursor could not be closed (<see cref="AudioSourceInput.GetRetirement" />).</exception>
    internal static AudioFileEntry? Admit(string fileName, string relativePath, long size, AssetSource source,
        IReadOnlyList<AudioCueSheetBinding> cueSheets, out string? refusal, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cueSheets);
        token.ThrowIfCancellationRequested();
        refusal = null;
        if (Path.GetExtension(fileName).Equals(".gbc", StringComparison.OrdinalIgnoreCase))
        {
            var bank = GbcWaveAudioRows.TryCreate(source, relativePath, size, token);
            refusal = bank is null ? "Not the THPS3 Game Boy Color ROM." : null;
            return bank;
        }

        if (Path.GetExtension(fileName).Length == 0)
        {
            var unnamed = AdmitUnnamed(source, token);
            if (unnamed is null)
            {
                refusal = "Neither a Wii DSP stream nor a VAG or raw SPU-ADPCM stream.";
                return null;
            }

            return CreateRow(fileName, relativePath, size, source, unnamed, cueSheets, token);
        }

        var candidate = source is FileSystemAssetSource { FileSystemPath: { } path }
            ? AdmitLoose(fileName, path, source, out refusal, token)
            : AdmitEntry(fileName, source, token);
        if (candidate is null)
        {
            refusal ??= "Not audio the Audio view listed.";
            return null;
        }

        return CreateRow(fileName, relativePath, size, source, candidate, cueSheets, token);
    }

    /// <summary>The folder scan's checks: the content gates of the named formats, then the format probe.</summary>
    private static Candidate? AdmitLoose(string fileName, string path, AssetSource source, out string? refusal,
        CancellationToken token)
    {
        refusal = null;
        if (LatePlatformAudio.HasSupportedFileName(fileName))
        {
            return LatePlatformAudio.ProbeSource(source, token) is { } late ? new Candidate { LatePlatform = late } : null;
        }

        if (!AudioConverterTabOperations.IsAudioFile(path, null, token))
        {
            return null;
        }

        var extension = Path.GetExtension(fileName);
        StandardAudioFormatSupport.ProbeResult? metadata = null;
        var standard = false;
        FormatProbe.FormatProbeResult probe;
        if (extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            probe = FormatProbeAudio.ProbeStandardWaveSource(source, out metadata, token);
            standard = true;
        }
        else if (extension.Equals(".wma", StringComparison.OrdinalIgnoreCase))
        {
            probe = FormatProbeAudio.ProbeWindowsMediaAudioSource(source, out metadata, token);
            standard = true;
        }
        else if (extension.Equals(".swav", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".strm", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".hwas", StringComparison.OrdinalIgnoreCase))
        {
            probe = FormatProbeAudio.ProbeNintendoDsSource(source, token);
        }
        else
        {
            probe = FormatProbe.ProbeAudio(path);
        }

        if (probe.Support == FormatProbe.FormatSupport.Unsupported)
        {
            refusal = probe.UnsupportedReason ?? "Unknown format";
            return null;
        }

        return new Candidate { StandardPrepared = standard, Duration = metadata?.DurationSeconds };
    }

    /// <summary>The archive scan's checks for one entry, which name its audio from its bytes where a name may lie.</summary>
    private static Candidate? AdmitEntry(string fileName, AssetSource source, CancellationToken token)
    {
        var extension = Path.GetExtension(fileName);
        var isDee = extension.Equals(".dee", StringComparison.OrdinalIgnoreCase);
        var isLatePlatform = LatePlatformAudio.HasSupportedFileName(fileName);
        var needsContentProbe = isDee || MobileAudioFormatSupport.NeedsContentProbe(fileName) || isLatePlatform;
        try
        {
            if (isDee)
            {
                return Thps4PcDeeAudio.ProbeSource(source, token) is { } dee
                    ? new Candidate { Duration = dee.DurationSeconds }
                    : null;
            }

            if (isLatePlatform)
            {
                return LatePlatformAudio.ProbeSource(source, token) is { } late
                    ? new Candidate { LatePlatform = late, StandardPrepared = true, Duration = late.DurationSeconds }
                    : null;
            }

            if (ZodiacSoundBank.HasSupportedFileName(fileName))
            {
                return ZodiacSoundBank.Probe(source.ReadBytes()) is not null ? new Candidate() : null;
            }

            if (extension.Equals(".gba", StringComparison.OrdinalIgnoreCase))
            {
                using var input = source.OpenRead(token);
                return GbaGaxCatalog.IsSupported(input, token) ? new Candidate() : null;
            }

            if (extension.Equals(".dat", StringComparison.OrdinalIgnoreCase))
            {
                return AdmitMobileDat(fileName, source, token);
            }

            MobileAudioFormatSupport.Info? mobile = null;
            var probeData = needsContentProbe
                ? MobileAudioFormatSupport.ReadContentProbeData(source, out _, out mobile, token)
                : null;
            var streamed = mobile?.Format;
            if (streamed is null && probeData is not null && probeData.AsSpan().StartsWith("#!AMR"u8))
            {
                streamed = "AMR";
            }
            else if (streamed is null && probeData is not null && probeData.AsSpan().StartsWith("OggS"u8))
            {
                streamed = "OGG";
            }

            if (streamed is not null)
            {
                return new Candidate
                {
                    StandardPrepared = true,
                    Duration = mobile?.DurationSeconds,
                    StreamedMobileFormat = streamed,
                    Mobile = mobile
                };
            }

            return AudioConverterTabOperations.IsAudioFile(fileName, probeData, token) ? new Candidate() : null;
        }
        catch (Exception error) when (needsContentProbe && error is not OperationCanceledException &&
                                      AudioSourceInput.GetRetirement(error) is null)
        {
            // The archive scan left an unreadable strict candidate out.
            return null;
        }
    }

    /// <summary>
    ///     The archive scan's checks for a .dat entry, a mobile sound only when its bytes say so: AMR, Ogg or MP3 must
    ///     give their metadata, a KVAG must fit the 64 MiB mobile limit, and any other sound is the mobile probe's.
    /// </summary>
    private static Candidate? AdmitMobileDat(string fileName, AssetSource source, CancellationToken token)
    {
        var probeData = MobileAudioFormatSupport.ReadContentProbeData(source, out _, out var mobile, token);
        if (mobile is not null)
        {
            return new Candidate
            {
                StandardPrepared = true,
                Duration = mobile.DurationSeconds,
                StreamedMobileFormat = mobile.Format,
                Mobile = mobile
            };
        }

        if (MobileAudioFormatSupport.StreamedContentFormat(probeData) is not null)
        {
            return null;
        }

        if (KvagAudio.HasMagic(probeData))
        {
            return KvagAudio.ProbeSource(source, token) is { } kvag && kvag.EncodedBytes + 14L <= 64 * 1024 * 1024
                ? new Candidate()
                : null;
        }

        return AudioConverterTabOperations.IsAudioFile(fileName, probeData, token) ? new Candidate() : null;
    }

    /// <summary>
    ///     The Audio view's checks for an unnamed file, loose or in an archive: a Wii DSP stream, else a VAG, KVAG or
    ///     raw SPU-ADPCM stream, read whole as the folder scan read it.
    /// </summary>
    private static Candidate? AdmitUnnamed(AssetSource source, CancellationToken token)
    {
        try
        {
            // As in the Audio view's scan, a header whose sample count reads "FSB3" is an FMOD bank, not a DSP stream.
            if (WiiDspAudio.ProbeSource(source, token) is { } dsp &&
                AudioConverterTabOperations.CanUseDspScanMetadata(dsp))
            {
                return new Candidate { Dsp = dsp, StandardPrepared = true, Duration = dsp.DurationSeconds };
            }

            return VagDecoder.ProbeHeaderlessSource(source, token) is not null ? new Candidate() : null;
        }
        catch (Exception error) when ((error is IOException or UnauthorizedAccessException) &&
                                      AudioSourceInput.GetRetirement(error) is null)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>The Audio view's row: its format, notice and duration from the admission and the format's probes.</summary>
    private static AudioFileEntry CreateRow(string fileName, string relativePath, long size, AssetSource source,
        Candidate candidate, IReadOnlyList<AudioCueSheetBinding> cueSheets, CancellationToken token)
    {
        if (candidate.Dsp is not null)
        {
            return new AudioFileEntry
            {
                FileName = fileName,
                AudioFormat = "DSP",
                Source = source,
                RelativePath = relativePath,
                Size = size,
                StandardMetadataPrepared = true,
                DurationSeconds = candidate.Duration,
                CueSheets = cueSheets
            };
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var lateMetadata = candidate.LatePlatform;
        var isLatePlatform = lateMetadata is not null;
        var duration = isLatePlatform ? lateMetadata!.DurationSeconds : candidate.Duration;
        if (duration is null && extension == ".dee")
        {
            duration = Thps4PcDeeAudio.ProbeSource(source, token)?.DurationSeconds;
        }

        byte[]? probeData = null;
        var streamed = candidate.StreamedMobileFormat;
        var streamedInfo = candidate.Mobile;
        if (!isLatePlatform && streamed is null && MobileAudioFormatSupport.NeedsContentProbe(fileName))
        {
            probeData = MobileAudioFormatSupport.ReadContentProbeData(source, out _, out streamedInfo, token);
            streamed = streamedInfo?.Format;
            if (streamed is null && probeData.AsSpan().StartsWith("#!AMR"u8))
            {
                streamed = "AMR";
            }
            else if (streamed is null && probeData.AsSpan().StartsWith("OggS"u8))
            {
                streamed = "OGG";
            }
        }

        if (streamed is not null)
        {
            duration = streamedInfo?.DurationSeconds;
        }

        token.ThrowIfCancellationRequested();
        string format;
        string? notice;
        if (isLatePlatform)
        {
            format = LatePlatformAudio.GetFormatDisplay(lateMetadata);
            notice = null;
        }
        else if (streamed is not null)
        {
            format = streamedInfo?.Format ?? streamed;
            notice = streamedInfo?.RecoveryNote;
        }
        else
        {
            format = AudioConverterTabOperations.DetectFormat(fileName, probeData);
            notice = probeData is null ? null : MobileAudioFormatSupport.Probe(probeData)?.RecoveryNote;
        }
        return new AudioFileEntry
        {
            FileName = fileName,
            AudioFormat = format,
            AudioNotice = notice,
            Source = source,
            RelativePath = relativePath,
            Size = size,
            StandardMetadataPrepared = candidate.StandardPrepared || isLatePlatform || streamed is not null,
            DurationSeconds = duration,
            CueSheets = cueSheets
        };
    }

    /// <summary>What an admission found out, kept for the row.</summary>
    private sealed record Candidate
    {
        /// <summary>Whether the standard, mobile or late-platform probe completed, known duration or not.</summary>
        internal bool StandardPrepared { get; init; }

        /// <summary>The duration a probe found.</summary>
        internal double? Duration { get; init; }

        /// <summary>The PS3 or Xbox 360 audio's metadata.</summary>
        internal LatePlatformAudioProbeResult? LatePlatform { get; init; }

        /// <summary>The streamed mobile format whose probe ran.</summary>
        internal string? StreamedMobileFormat { get; init; }

        /// <summary>That probe's metadata, or null for malformed content.</summary>
        internal MobileAudioFormatSupport.Info? Mobile { get; init; }

        /// <summary>The Wii DSP stream an unnamed file is.</summary>
        internal WiiDspAudioProbeResult? Dsp { get; init; }
    }
}
