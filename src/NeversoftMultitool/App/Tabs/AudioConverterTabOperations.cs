using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Audio.Gba;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool;

internal static partial class AudioConverterTabOperations
{
    private static readonly string[] SupportedExtensions =
    [
        ".adx", ".xa", ".vab", ".vag", ".kat", ".sfx", ".seq", ".pcm", ".snd", ".dee", ".smo", ".pss", ".pmf", ".vid",
        ..HandheldAudioFormatSupport.Extensions,
        ..StandardAudioFormatSupport.Extensions,
        // PSP ATRAC3/ATRAC3plus and the Wii builds' audio-only VID1 movies,
        // which ship named .ogg (content-gated on the VID1 magic downstream).
        ".ogg", ".amr", ".kvag", ".mp3", ".ott", ".mid", ".midi", ".mmf", ".smaf"
    ];

    public static bool IsAudioFile(string path) => IsAudioFile(path, null);

    public static bool IsAudioFile(string path, byte[]? data)
        => IsAudioFile(path, data, CancellationToken.None);

    /// <summary>Classifies existing audio candidates with cancellable content probes during directory scans.</summary>
    /// <param name="path">The original candidate name or loose-file path.</param>
    /// <param name="data">Optional already-owned bytes; no new copy is made.</param>
    /// <param name="cancellationToken">Cancels admission and each format probe that supports cancellation.</param>
    /// <returns>The existing format-specific audio eligibility verdict.</returns>
    /// <exception cref="OperationCanceledException">The caller canceled classification.</exception>
    internal static bool IsAudioFile(string path, byte[]? data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A full ROM is a candidate parent, never a guessed carved PTR/WBK
        // pair. Keep unsupported ROMs visible with their catalog diagnostic.
        if (IsN64RomCandidate(path))
        {
            return true;
        }

        if (ZodiacSoundBank.HasSupportedFileName(path))
        {
            return data == null ? ZodiacSoundBank.Probe(path) != null : ZodiacSoundBank.Probe(data) != null;
        }

        if (LatePlatformAudio.HasSupportedFileName(path))
        {
            return data != null
                ? LatePlatformAudio.Probe(path, data, cancellationToken) != null
                : File.Exists(path) && ProbeLatePlatformFile(path, cancellationToken) != null;
        }

        if (ThawXmaBank.HasSupportedFileName(path)
            || Fsb3AudioBank.HasSupportedFileName(path))
        {
            return true;
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".dat")
        {
            return (data != null ? MobileAudioFormatSupport.Probe(data) : MobileAudioFormatSupport.Probe(path)) != null;
        }

        if (ext is ".dee" or ".smo" or ".pmf")
        {
            if (data != null)
            {
                return ext switch
                {
                    ".dee" => Thps4PcDeeAudio.Probe(data) != null,
                    ".smo" => Thps4PcSmoAudio.Probe(data) != null,
                    _ => PsmfAudioExtractor.Probe(data, cancellationToken)?.HasAudio == true
                };
            }

            // Loose-file scans can reject foreign/malformed DEE content before
            // materializing a row. Archive scans pass bytes through the overload.
            if (File.Exists(path))
            {
                return ext switch
                {
                    ".dee" => Thps4PcDeeAudio.Probe(path, cancellationToken) != null,
                    ".smo" => Thps4PcSmoAudio.Probe(path, cancellationToken) != null,
                    _ => PsmfAudioExtractor.Probe(path, cancellationToken)?.HasAudio == true
                };
            }

            return false;
        }

        // The GAX banner can occur anywhere; loose discovery scans bounded chunks
        // while already-owned archive bytes keep the existing span verdict.
        if (ext == ".gba")
        {
            if (data != null)
            {
                return GbaGaxCatalog.IsSupported(data);
            }

            if (!File.Exists(path))
            {
                return false;
            }

            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.SequentialScan);
            return GbaGaxCatalog.IsSupported(input, cancellationToken);
        }

        return SupportedExtensions.Contains(ext);
    }

    public static bool IsSfxCueSheet(string path)
    {
        return Path.GetExtension(path).Equals(".sfx", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds supported loose audio while leaving compound-audio metadata ownership with this scan.</summary>
    /// <param name="inputDir">The original directory searched recursively.</param>
    /// <param name="cancellationToken">Cancels discovery and compound-audio inspection.</param>
    /// <returns>The original ordered supported candidates.</returns>
    public static List<string> FindAudioFiles(string inputDir, CancellationToken cancellationToken = default)
        => FindAudioFiles(inputDir, null, cancellationToken);

    /// <summary>Finds loose audio and optionally retains each admitted compound audio file's exact metadata.</summary>
    /// <param name="inputDir">The original directory searched recursively.</param>
    /// <param name="latePlatformMetadata">Receives one completed probe per supported PS3 or Xbox 360 file.</param>
    /// <param name="cancellationToken">Cancels discovery and compound-audio metadata inspection.</param>
    /// <returns>The original ordered audio candidates, including supported extensionless sources.</returns>
    /// <remarks>Malformed or ordinarily unreadable compound files remain excluded. Failed input retirement
    /// propagates with its existing owner marker rather than becoming an ordinary unsupported-file result.</remarks>
    internal static List<string> FindAudioFiles(string inputDir,
        IDictionary<string, LatePlatformAudioProbeResult?>? latePlatformMetadata,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var allFiles = Directory.GetFiles(inputDir, "*", SearchOption.AllDirectories);
        cancellationToken.ThrowIfCancellationRequested();
        List<string> audioFiles = [];
        foreach (var file in allFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LatePlatformAudio.HasSupportedFileName(file))
            {
                if (ProbeLatePlatformFile(file, cancellationToken) is not { } metadata)
                {
                    continue;
                }
                latePlatformMetadata?.Add(file, metadata);
                audioFiles.Add(file);
            }
            else if (IsAudioFile(file, null, cancellationToken))
            {
                audioFiles.Add(file);
            }
        }

        audioFiles.AddRange(allFiles
            .Where(static file => string.IsNullOrEmpty(Path.GetExtension(file)))
            .Where(file => IsSupportedHeaderlessAudioFile(file, cancellationToken)));

        return audioFiles;
    }

    /// <summary>Inspects one original loose compound-audio source while preserving its admission failure policy.</summary>
    /// <param name="path">The exact physical file with its format-bearing suffix.</param>
    /// <param name="cancellationToken">Cancels source opening, snapshot preparation and parsing.</param>
    /// <returns>Supported metadata, or null for malformed content and ordinary access failures.</returns>
    /// <exception cref="OperationCanceledException">The caller canceled inspection.</exception>
    /// <exception cref="IOException">A source cursor or snapshot cannot retire and retains a retryable owner.</exception>
    private static LatePlatformAudioProbeResult? ProbeLatePlatformFile(string path,
        CancellationToken cancellationToken)
    {
        try
        {
            return LatePlatformAudio.ProbeSource(new FileSystemAssetSource(path), cancellationToken);
        }
        catch (Exception error) when ((error is IOException or UnauthorizedAccessException)
                                      && AudioSourceInput.GetRetirement(error) is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public static string DetectFormat(string extensionOrPath, byte[]? data = null)
    {
        if (ZodiacSoundBank.HasSupportedFileName(extensionOrPath))
        {
            return "Zodiac SFX";
        }

        if (MobileAudioFormatSupport.NeedsContentProbe(extensionOrPath))
        {
            if (data == null && File.Exists(extensionOrPath))
            {
                data = MobileAudioFormatSupport.ReadContentProbeData(extensionOrPath, out _, out var metadata);
                if (metadata is not null)
                {
                    return metadata.Format;
                }
            }

            if (data != null)
            {
                if (KvagAudio.HasMagic(data))
                {
                    return "KVAG";
                }

                if (NokiaOtaAudio.HasMagic(data))
                {
                    return "OTA";
                }

                if (StandardMidiFile.HasMagic(data))
                {
                    return "MIDI";
                }

                if (SmafFile.HasMagic(data))
                {
                    return "SMAF";
                }

                if (data.AsSpan().StartsWith("OggS"u8))
                {
                    return "OGG";
                }

                if (data.AsSpan().StartsWith("#!AMR"u8))
                {
                    return "AMR";
                }

                if (MobileAudioFormatSupport.Probe(data)?.Format == "MP3")
                {
                    return "MP3";
                }
            }
        }

        if (LatePlatformAudio.HasSupportedFileName(extensionOrPath))
        {
            var probe = data switch
            {
                not null => LatePlatformAudio.Probe(extensionOrPath, data),
                _ when File.Exists(extensionOrPath) => ProbeLatePlatformFile(extensionOrPath, CancellationToken.None),
                _ => null
            };
            return LatePlatformAudio.GetFormatDisplay(probe);
        }

        if (ThawXmaBank.HasSupportedFileName(extensionOrPath))
        {
            return "THAW XMA";
        }

        if (Fsb3AudioBank.HasSupportedFileName(extensionOrPath)
            || data != null && Fsb3AudioBank.IsFsb3(data))
        {
            return "FSB3";
        }

        var extension = Path.GetExtension(extensionOrPath).ToLowerInvariant();
        if (extension.Length == 0
            && extensionOrPath.Length > 0
            && extensionOrPath[0] == '.')
        {
            extension = extensionOrPath.ToLowerInvariant();
        }

        return extension switch
        {
            ".z64" => "N64 ROM",
            ".adx" => "ADX",
            ".xa" => "XA",
            ".vab" => "VAB",
            ".vag" => "VAG",
            ".kvag" => "KVAG",
            ".amr" => "AMR",
            ".mp3" => "MP3",
            ".ott" => "OTA",
            ".mid" or ".midi" => "MIDI",
            ".mmf" or ".smaf" => "SMAF",
            ".pcm" => "PCM",
            ".snd" => "SND",
            ".dee" => "DEE",
            ".smo" => "SMO",
            ".pss" => "PSS",
            ".pmf" => "PMF",
            ".vid" => "VID",
            ".ogg" => "VID",
            ".kat" => "KAT",
            ".sfx" => "SFX",
            ".seq" => "SEQ",
            ".gba" => "GAX",
            "" when data != null && WiiDspAudio.IsWiiDsp(data) => "DSP",
            "" => "VAG",
            _ => HandheldAudioFormatSupport.DetectFormat(extension)
                 ?? StandardAudioFormatSupport.DetectFormat(extension)
                 ?? "Unknown"
        };
    }

    public static bool IsSupportedHeaderlessAudioData(byte[] data)
    {
        return WiiDspAudio.IsWiiDsp(data)
               || (data.Length > 0 && data.Length % 16 == 0 && VagDecoder.Probe(data) != null);
    }

    public static bool IsWiiDspAudioData(byte[] data) => WiiDspAudio.IsWiiDsp(data);

    /// <summary>Retains the earlier FSB3 content priority when a complete DSP header has the same first word.</summary>
    /// <param name="metadata">The exact complete DSP scan verdict, without a second source opening.</param>
    /// <returns>True when cached DSP metadata can replace the original full-byte row classification.</returns>
    /// <remarks>An ambiguous first word keeps the existing byte fallback and its format/recovery rules.</remarks>
    internal static bool CanUseDspScanMetadata(WiiDspAudioProbeResult? metadata)
    {
        return metadata is not null && metadata.SampleCount != BinaryPrimitives.ReadInt32BigEndian("FSB3"u8);
    }

    /// <summary>Recognizes a loose extensionless DSP stream or aligned raw VAG using the existing source probes.</summary>
    /// <param name="filePath">The physical file borrowed for classification; each probe owns its new cursor.</param>
    /// <param name="cancellationToken">Cancels opening and bounded validation before or during either probe.</param>
    /// <returns>True for a supported complete stream; false for ordinary unreadable or rejected candidates.</returns>
    /// <exception cref="OperationCanceledException">The caller cancels discovery.</exception>
    /// <exception cref="IOException">Marked input retirement failed and must reach the scan owner before source release.</exception>
    private static bool IsSupportedHeaderlessAudioFile(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (WiiDspAudio.Probe(filePath, cancellationToken) != null)
            {
                return true;
            }

            var probe = VagDecoder.ProbeHeaderlessSource(new FileSystemAssetSource(filePath), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return probe != null;
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
                                   && AudioSourceInput.GetRetirement(ex) is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>Resolves original child rows lazily, using existing source cursors for supported archived banks.</summary>
    /// <param name="parent">The original parent row whose source owner remains retained by the caller.</param>
    /// <param name="cancellationToken">Cancels preparation and the selected bank's existing metadata parser.</param>
    /// <returns>Original sample identities in the existing bank order, or an empty list for an unsupported bank.</returns>
    public static List<AudioSampleEntry> EnumerateChildren(AudioFileEntry parent,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent.AudioFormat == "N64 ROM")
        {
            return EnumerateN64Children(parent, cancellationToken);
        }

        if (parent.AudioFormat == "THAW XMA")
        {
            if (parent.Source.FileSystemPath is { } xmaPath)
            {
                return EnumerateThawXmaChildren(parent, ThawXmaBank.Probe(xmaPath, cancellationToken));
            }

            return EnumerateThawXmaChildren(parent,
                ThawXmaBank.ProbeSource(parent.Source, parent.FileName, cancellationToken));
        }

        if (parent is { AudioFormat: "FSB3", Source.FileSystemPath: { } path })
        {
            return EnumerateFsbChildren(parent, Fsb3AudioBank.Probe(path, cancellationToken));
        }

        if (parent.AudioFormat == "FSB3")
        {
            return EnumerateFsbChildren(parent, Fsb3AudioBank.Probe(parent.Source, cancellationToken));
        }

        if (parent.AudioFormat == "XA")
        {
            return EnumerateXaChannels(XaExtractor.ProbeSource(parent.Source, cancellationToken).Channels, parent);
        }

        if (parent.AudioFormat == "VAB" && parent.CueSheets.Count == 0)
        {
            return ProjectVabSamples(parent, VabExtractor.EnumerateSamples(parent.Source, cancellationToken));
        }

        if (parent.AudioFormat == "KAT" && parent.CueSheets.Count == 0)
        {
            return ProjectKatSamples(parent, KatExtractor.EnumerateSamples(parent.Source, cancellationToken));
        }

        return EnumerateChildren(parent, parent.Source.ReadBytes(), cancellationToken);
    }

    /// <summary>
    ///     Projects an already prepared bank payload into its existing sample identities.
    ///     Source-backed XA metadata uses the bounded channel probe instead.
    /// </summary>
    internal static List<AudioSampleEntry> EnumerateChildren(
        AudioFileEntry parent, byte[] data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return parent.AudioFormat switch
        {
            "Zodiac SFX" => ZodiacSoundBank.Parse(data).Entries.Select(entry => new AudioSampleEntry
            {
                Parent = parent,
                SampleIndex = entry.Index,
                Encoding = "KVAG/SSI",
                SampleRate = entry.SampleRate,
                Channels = entry.Channels,
                DataSize = entry.EncodedBytes,
                DurationSeconds = entry.DurationSeconds
            }).ToList(),
            "VAB" => EnumerateVabChildren(parent, data),
            "KAT" => EnumerateKatChildren(parent, data),
            "XA" => EnumerateXaChannels(XaExtractor.EnumerateChannels(data), parent),
            "FSB3" => EnumerateFsbChildren(parent, Fsb3AudioBank.Probe(data, cancellationToken)),
            "GAX" => EnumerateGaxChildren(parent, data),
            _ => []
        };
    }

    // A GBA ROM is a bank of songs and stored samples; the rows are the catalog's,
    // so the tab and the gba-audio/gba-music commands name and decode alike.
    private static List<AudioSampleEntry> EnumerateGaxChildren(AudioFileEntry parent, byte[] data)
    {
        return GbaGaxCatalog.Enumerate(data)
            .Select(entry => new AudioSampleEntry
            {
                Parent = parent,
                SampleIndex = entry.Ordinal,
                SampleName = entry.Name,
                GaxEntry = entry,
                Encoding = entry.Encoding,
                SampleRate = entry.SampleRate,
                Channels = 1,
                DataSize = entry.DataSize,
                DurationSeconds = entry.DurationSeconds
            })
            .ToList();
    }

    /// <summary>Prepares one GAX row through the portable operation without collecting whole-song PCM.</summary>
    /// <param name="source">The original ROM source retained by the existing preview owner.</param>
    /// <param name="data">The already-read ROM bytes, borrowed unchanged throughout synthesis.</param>
    /// <param name="entry">The exact selected song or sample row.</param>
    /// <param name="stem">The preview's existing unique source stem.</param>
    /// <param name="tempDir">The preview owner's temporary output directory.</param>
    /// <param name="cancellationToken">Cancels synthesis and staged publication with the preview generation.</param>
    /// <returns>The completed preview path, or null when the row has no renderable content.</returns>
    /// <exception cref="OperationCanceledException">Preview preparation or publication was canceled.</exception>
    private static string? ConvertGaxPreview(AssetSource source, byte[] data, GbaGaxEntry entry,
        string stem, string tempDir, CancellationToken cancellationToken)
    {
        var outputStem = $"{stem}_{entry.Name}";
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", tempDir, outputStem)
        {
            Payload = data,
            GaxEntry = entry
        };
        var result = AudioConversionOperations.Execute(request, cancellationToken);
        return result.Success ? Path.Combine(tempDir, outputStem + ".wav") : null;
    }

    private static List<AudioSampleEntry> EnumerateFsbChildren(
        AudioFileEntry parent,
        Fsb3BankInfo? bank)
    {
        if (bank == null)
        {
            return [];
        }

        return bank.Samples.Select(sample => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = sample.Index,
            SampleName = sample.Name,
            Encoding = sample.Codec == Fsb3AudioCodec.MpegLayer3 ? "MP3" : "XMA1",
            SampleRate = sample.SampleRate,
            Channels = sample.Channels,
            DataSize = sample.CompressedSize,
            DurationSeconds = sample.DurationSeconds
        }).ToList();
    }

    private static List<AudioSampleEntry> EnumerateThawXmaChildren(
        AudioFileEntry parent,
        ThawXmaBankInfo? bank)
    {
        if (bank == null)
        {
            return [];
        }

        return bank.Samples.Select(sample => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = sample.Index,
            SampleName = sample.Name,
            Encoding = "XMA1",
            SampleRate = sample.SampleRate,
            Channels = sample.Channels,
            DataSize = sample.CompressedSize
        }).ToList();
    }

    private static List<AudioSampleEntry> EnumerateVabChildren(AudioFileEntry parent, byte[] data)
    {
        var cues = EnumerateResolvedCueChildren(parent, data);
        return cues.Count > 0
            ? cues
            : ProjectVabSamples(parent, VabExtractor.EnumerateSamples(data));
    }

    /// <summary>Projects raw VAB samples without changing their ordinals, authored rates or decoded duration.</summary>
    /// <param name="parent">The retained bank row that owns the projected samples.</param>
    /// <param name="samples">Metadata from the existing byte or bounded source reader, in bank order.</param>
    /// <returns>Rows retaining the original parent and sample identity.</returns>
    private static List<AudioSampleEntry> ProjectVabSamples(AudioFileEntry parent,
        IEnumerable<VabExtractor.VabSampleInfo> samples) => samples.Select(sample => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = sample.Index,
            Encoding = "SPU-ADPCM",
            SampleRate = sample.SampleRate,
            Channels = 1,
            DataSize = sample.DataSize,
            DurationSeconds = AudioDurationProbe.FromDecodedFrames(sample.DecodedFrameCount, sample.SampleRate)
        }).ToList();

    private static List<AudioSampleEntry> EnumerateKatChildren(AudioFileEntry parent, byte[] data)
    {
        var cues = EnumerateResolvedCueChildren(parent, data);
        return cues.Count > 0
            ? cues
            : ProjectKatSamples(parent, KatExtractor.EnumerateSamples(data));
    }

    /// <summary>Projects raw KAT samples without changing source ordinals, encoding, rates or duration.</summary>
    /// <param name="parent">The retained bank row owning the sample identities.</param>
    /// <param name="samples">Original ordered metadata from the byte or bounded source route.</param>
    /// <returns>Rows retaining the original bank and zero-based sample identity.</returns>
    private static List<AudioSampleEntry> ProjectKatSamples(AudioFileEntry parent,
        IEnumerable<KatExtractor.KatSampleInfo> samples) => samples.Select(sample => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = sample.Index,
            Encoding = sample.Encoding,
            SampleRate = sample.SampleRate,
            Channels = sample.Channels,
            DataSize = sample.DataSize,
            DurationSeconds = AudioDurationProbe.FromDecodedFrames(sample.DecodedFrameCount, sample.SampleRate)
        }).ToList();

    private static List<AudioSampleEntry> EnumerateResolvedCueChildren(AudioFileEntry parent, byte[] bankData)
    {
        if (parent.CueSheets.Count == 0)
        {
            return [];
        }

        var bank = new SfxExtractor.SfxBankBytes(bankData, parent.AudioFormat);
        var decodedFrames = EnumerateDecodedFrames(parent.AudioFormat, bankData);
        var children = new List<AudioSampleEntry>();
        foreach (var sheet in parent.CueSheets)
        {
            try
            {
                var sfxData = sheet.Source.ReadBytes();
                if (!SfxExtractor.TryResolveSamples(sfxData, bank, out var resolution, out _) ||
                    resolution.Kind != SfxResolutionKind.ResolvedCues)
                {
                    continue;
                }

                children.AddRange(resolution.Samples.Select(sample =>
                {
                    decodedFrames.TryGetValue(sample.BankSampleIndex, out var decodedFrameCount);
                    return new AudioSampleEntry
                    {
                        Parent = parent,
                        SampleIndex = sample.BankSampleIndex,
                        CueIndex = sample.CueIndex,
                        CueSheet = sheet,
                        Encoding = $"{sample.Encoding} via {sheet.FileName}",
                        SampleRate = sample.SampleRate,
                        Channels = sample.Channels,
                        DataSize = sample.DataSize,
                        DurationSeconds = AudioDurationProbe.FromDecodedFrames(
                            decodedFrameCount,
                            sample.SampleRate)
                    };
                }));
            }
            catch
            {
                // One unreadable sheet must not suppress other resolved sheets
                // or the raw bank fallback below.
            }
        }

        return children;
    }

    private static Dictionary<int, long?> EnumerateDecodedFrames(string bankFormat, byte[] bankData)
    {
        return bankFormat switch
        {
            "VAB" => VabExtractor.EnumerateSamples(bankData)
                .ToDictionary(static sample => sample.Index, static sample => sample.DecodedFrameCount),
            "KAT" => KatExtractor.EnumerateSamples(bankData)
                .ToDictionary(static sample => sample.Index, static sample => sample.DecodedFrameCount),
            _ => new Dictionary<int, long?>()
        };
    }

    /// <summary>
    ///     One child row per interleaved XA channel. Single-channel (and raw,
    ///     non-sectored) XA yields no children so the file stays a flat row.
    /// </summary>
    /// <param name="channels">Original channel identities from one completed metadata scan.</param>
    /// <param name="parent">The retained parent row that owns each child.</param>
    /// <returns>Rows for interleaved channels, or an empty list for a flat parent.</returns>
    internal static List<AudioSampleEntry> EnumerateXaChannels(
        IReadOnlyList<XaExtractor.XaChannelInfo> channels, AudioFileEntry parent)
    {
        if (channels.Count <= 1)
        {
            return [];
        }

        return channels.Select(channel => new AudioSampleEntry
        {
            Parent = parent,
            SampleIndex = channel.ChannelNumber,
            Encoding = $"Channel {channel.ChannelNumber:D2}",
            SampleRate = channel.SampleRate,
            Channels = channel.IsStereo ? 2 : 1,
            DataSize = channel.DataSize,
            DurationSeconds = channel.DurationSeconds
        }).ToList();
    }

    /// <summary>Preserves GUI bank/catalog interpretation and delegates supported stream and late compound-audio sources.</summary>
    /// <param name="entry">The exact parent row whose source is retained by the conversion controller.</param>
    /// <param name="outputDir">The preflighted batch destination.</param>
    /// <param name="vabSampleRate">The VAB-only rate; zero keeps automatic tone-table interpretation.</param>
    /// <param name="outputStem">The stem planned from the full original parent set.</param>
    /// <param name="midiOptions">Captured MIDI rendering settings.</param>
    /// <param name="cancellationToken">The existing GUI conversion token.</param>
    /// <returns>The original decoder or catalog result without changing batch status policy.</returns>
    public static AudioConvertResult ConvertFile(
        AudioFileEntry entry,
        string outputDir,
        int vabSampleRate,
        string outputStem,
        MidiRenderOptions? midiOptions = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.AudioFormat == "N64 ROM")
        {
            return ConvertN64Rom(entry, outputDir, outputStem, cancellationToken);
        }

        var source = entry.Source;
        // Physical AT3 retains complete preparation: its path decoder's short fallback probe can miss later RIFF chunks.
        if (entry.AudioFormat == "ADX" || entry.AudioFormat == "AT3" && source.FileSystemPath is null
            || entry.AudioFormat is "KAT" or "VAB" && entry.CueSheets.Count == 0)
        {
            return ConvertResolved(entry, outputDir, outputStem,
                sampleRate: entry.AudioFormat == "VAB" ? vabSampleRate : 0, midiOptions: midiOptions,
                cancellationToken: cancellationToken);
        }

        if (entry.AudioFormat is "SMAF" or "MIDI" or "DSP" or "THAW XMA" or "WAV" or "WMA" or "VID" or "FSB3" or "DEE" or "SMO" or "PMF" or "PCM" or "SND" or "VAG" or "KVAG"
            or "PS3 MP3" or "PS3 FSB3" or "XMA1" or "XA" or "PSS" or "GAX" or "AMR" or "MP3" or "OGG"
            or "SWAV" or "STRM" or "HWAS")
        {
            return ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions,
                cancellationToken: cancellationToken);
        }

        if (entry.AudioFormat == "OTA")
        {
            NokiaOtaOutputProtection.Preflight([source], [Path.Combine(outputDir, outputStem + ".wav")],
                cancellationToken);
        }

        var data = source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        return entry.AudioFormat switch
        {
            "VAB" => ConvertVabBank(entry, data, outputStem, outputDir, vabSampleRate, cancellationToken),
            "KAT" => ConvertKatBank(entry, data, outputStem, outputDir, cancellationToken),
            _ => ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions, payload: data,
                cancellationToken: cancellationToken)
        };
    }

    /// <summary>Executes the portable operation without transferring ownership or changing GUI rate defaults.</summary>
    /// <param name="entry">The retained row providing original identity and companion resolution.</param>
    /// <param name="outputDirectory">The caller's destination.</param>
    /// <param name="outputStem">The caller's explicit stem.</param>
    /// <param name="sampleRate">An effective rate supplied only by the VAB workflow; other routes keep zero.</param>
    /// <param name="midiOptions">The captured MIDI options.</param>
    /// <param name="payload">Required prepared bytes for existing byte/companion routes; null delegates source preparation.</param>
    /// <param name="bankSampleIndex">Optional VAB/KAT/FSB3/THAW sample or native XA channel identity; null retains whole-file conversion.</param>
    /// <param name="cancellationToken">The existing conversion or preview token.</param>
    /// <returns>The common synchronous execution result, with its exceptions left to the existing caller.</returns>
    private static AudioConvertResult ConvertResolved(AudioFileEntry entry, string outputDirectory, string outputStem,
        int sampleRate = 0, MidiRenderOptions? midiOptions = null, byte[]? payload = null,
        int? bankSampleIndex = null, CancellationToken cancellationToken = default)
    {
        var request = new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,
            outputDirectory, outputStem, sampleRate, midiOptions)
        {
            Payload = payload,
            BankSampleIndex = bankSampleIndex
        };
        return AudioConversionOperations.Execute(request, cancellationToken);
    }

    /// <summary>Prefers the bank's resolved cue sheets and otherwise runs common VAB conversion.</summary>
    /// <param name="entry">The original bank row and exact cue bindings.</param>
    /// <param name="data">The already-read bank payload.</param>
    /// <param name="outputStem">The preplanned bank output stem.</param>
    /// <param name="outputDir">The captured destination.</param>
    /// <param name="sampleRate">The GUI's VAB rate, including zero for Auto.</param>
    /// <param name="cancellationToken">The existing conversion token.</param>
    /// <returns>The cue export result or the raw-bank result with its unchanged sample count.</returns>
    private static AudioConvertResult ConvertVabBank(
        AudioFileEntry entry,
        byte[] data,
        string outputStem,
        string outputDir,
        int sampleRate,
        CancellationToken cancellationToken)
    {
        return TryConvertOwnedCueSheets(entry, data, outputStem, outputDir, out var result, cancellationToken)
            ? result
            : ConvertResolved(entry, outputDir, outputStem, sampleRate, payload: data,
                cancellationToken: cancellationToken);
    }

    /// <summary>Prefers resolved KAT cue sheets without duplicating the common raw-bank converter.</summary>
    /// <param name="entry">The original bank row and exact cue bindings.</param>
    /// <param name="data">The already-read bank payload.</param>
    /// <param name="outputStem">The preplanned output stem.</param>
    /// <param name="outputDir">The captured destination.</param>
    /// <param name="cancellationToken">The existing conversion token.</param>
    /// <returns>The original cue result or common raw-bank result.</returns>
    private static AudioConvertResult ConvertKatBank(
        AudioFileEntry entry,
        byte[] data,
        string outputStem,
        string outputDir,
        CancellationToken cancellationToken)
    {
        return TryConvertOwnedCueSheets(entry, data, outputStem, outputDir, out var result, cancellationToken)
            ? result
            : ConvertResolved(entry, outputDir, outputStem, payload: data, cancellationToken: cancellationToken);
    }

    /// <summary>Reads original cue sheets under the existing source owner and forwards cancellation through portable extraction.</summary>
    /// <param name="entry">The original bank row with captured sheet bindings.</param><param name="bankData">Borrowed prepared bank bytes.</param>
    /// <param name="outputStem">The existing bank output stem.</param><param name="outputDir">Caller-owned destination.</param>
    /// <param name="result">The cue result, or the existing empty result when uncanceled resolution requests raw-bank fallback.</param>
    /// <param name="cancellationToken">The Shared job token, checked around every synchronous sheet read.</param>
    /// <returns>Whether a true cue sheet was exported without invoking raw-bank fallback.</returns>
    /// <exception cref="OperationCanceledException">The existing job canceled; unreadable-sheet compatibility cannot suppress cancellation.</exception>
    private static bool TryConvertOwnedCueSheets(
        AudioFileEntry entry,
        byte[] bankData,
        string outputStem,
        string outputDir,
        out AudioConvertResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sheets = new List<SfxCueSheetBatchInput>(entry.CueSheets.Count);
        foreach (var binding in entry.CueSheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var data = binding.Source.ReadBytes();
                cancellationToken.ThrowIfCancellationRequested();
                sheets.Add(new SfxCueSheetBatchInput(binding.FileName, binding.RelativePath, data));
            }
            catch
            {
                cancellationToken.ThrowIfCancellationRequested();
                // An unreadable sheet is not a reason to hide other resolved
                // cues, and cannot suppress the raw-bank fallback when none do.
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (SfxCueSheetBatchExporter.TryExtractToWav(
                sheets,
                outputStem,
                new SfxExtractor.SfxBankBytes(bankData, entry.AudioFormat),
                outputDir,
                out var cueResult,
                cancellationToken))
        {
            result = cueResult;
            return true;
        }

        result = new AudioConvertResult();
        return false;
    }

    /// <summary>Prepares one preview without publishing output from an obsolete source or selection.</summary>
    /// <param name="item">The exact parent or sample selected for playback.</param>
    /// <param name="tempDir">The owned preview preparation directory.</param>
    /// <param name="vabSampleRate">The requested sample rate for VAB previews.</param>
    /// <param name="midiOptions">Captured MIDI rendering options, or the existing defaults.</param>
    /// <param name="cancellationToken">The selection and source lifetime token.</param>
    /// <returns>The prepared WAV path, or null when the item has no supported playable timeline.</returns>
    /// <exception cref="OperationCanceledException">Preparation was canceled before or during decoding.</exception>
    public static string? ConvertForPreview(
        IListEntry item,
        string tempDir,
        int vabSampleRate,
        MidiRenderOptions? midiOptions = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (item is AudioSampleEntry { N64Entry: not null } n64Sample)
        {
            var n64Path = ConvertN64Preview(n64Sample, tempDir, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return n64Path;
        }

        if (item is AudioFileEntry { AudioFormat: "N64 ROM" })
        {
            return null; // A ROM parent has no single playable timeline.
        }

        if (item is AudioFileEntry { AudioFormat: "VAB" or "KAT" })
        {
            return null; // Bank parents have no single playable timeline; their sample and cue rows own playback.
        }
        // Legacy decoders can finish after cancellation. Keep their files separate from a replacement
        // preview, and wait for the caller to drain preparation before retiring the owning directory.
        var conversionDir = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(conversionDir);
        var path = item switch
        {
            AudioFileEntry parent => ConvertFilePreview(parent, conversionDir, midiOptions, cancellationToken),
            AudioSampleEntry sample => ConvertSamplePreview(sample, conversionDir, vabSampleRate, cancellationToken),
            _ => null
        };
        cancellationToken.ThrowIfCancellationRequested();
        return path;
    }

    public static string FormatTime(TimeSpan ts)
    {
        return TimeDisplay.Format(ts);
    }

    /// <summary>Runs common single-source conversion while retaining the preview's existing format and output rules.</summary>
    /// <param name="parent">The exact selected parent with retained source and companions.</param>
    /// <param name="tempDir">The pane-owned preview destination.</param>
    /// <param name="cancellationToken">Cancels obsolete preview preparation.</param>
    /// <param name="midiOptions">Captured MIDI audition settings.</param>
    /// <returns>The existing direct or first-channel WAV path, or null when no supported preview was produced.</returns>
    /// <exception cref="InvalidDataException">A recognized synthesis route fails.</exception>
    /// <exception cref="NotSupportedException">The selected SEQ is not a supported song.</exception>
    private static string? ConvertFilePreview(
        AudioFileEntry parent,
        string tempDir,
        MidiRenderOptions? midiOptions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent.AudioFormat == "SMAF")
        {
            var smafStem = Path.GetFileNameWithoutExtension(parent.FileName);
            var smafResult = ConvertResolved(parent, tempDir, smafStem, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!smafResult.Success)
            {
                throw new InvalidDataException(smafResult.ErrorMessage ?? "Failed to render SMAF audition.");
            }

            return Path.Combine(tempDir, smafStem + ".wav");
        }

        if (parent.AudioFormat == "MIDI")
        {
            var midiStem = Path.GetFileNameWithoutExtension(parent.FileName);
            var midiResult = ConvertResolved(parent, tempDir, midiStem, midiOptions: midiOptions,
                cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!midiResult.Success)
            {
                throw new InvalidDataException(midiResult.ErrorMessage ?? "Failed to render MIDI audition.");
            }

            return Path.Combine(tempDir, midiStem + ".wav");
        }

        if (parent.AudioFormat == "DSP")
        {
            var dspStem = Path.GetFileNameWithoutExtension(parent.FileName);
            var dspResult = ConvertResolved(parent, tempDir, dspStem, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!dspResult.Success)
            {
                throw new InvalidDataException(dspResult.ErrorMessage ?? "Failed to decode Nintendo DSP-ADPCM stream");
            }

            var dspWavPath = Path.Combine(tempDir, dspStem + ".wav");
            return File.Exists(dspWavPath) ? dspWavPath : null;
        }

        if (parent.AudioFormat is "DEE" or "SMO" && parent.Source.FileSystemPath is { } carrierPath)
        {
            // Preserve direct file-access failures before the decoder's unsupported-input boundary.
            cancellationToken.ThrowIfCancellationRequested();
            using var carrier = File.OpenRead(carrierPath);
            _ = carrier.ReadByte();
            cancellationToken.ThrowIfCancellationRequested();
        }

        // Source operations prepare ordinary streams and Bink carriers; physical AT3 retains its complete RIFF probe.
        var data = parent.AudioFormat.Equals("WAV", StringComparison.OrdinalIgnoreCase)
            || parent.AudioFormat.Equals("WMA", StringComparison.OrdinalIgnoreCase)
            || parent.AudioFormat.Equals("VID", StringComparison.OrdinalIgnoreCase)
            || parent.AudioFormat is "ADX" or "AMR" or "MP3" or "OGG" or "DEE" or "SMO"
            || parent.AudioFormat == "PMF"
            || parent.AudioFormat == "PSS"
            || parent.AudioFormat == "PCM"
            || parent.AudioFormat == "SND"
            || parent.AudioFormat == "XA"
            || parent.AudioFormat is "VAG" or "KVAG" or "SWAV" or "STRM" or "HWAS"
            || parent.AudioFormat is "PS3 MP3" or "PS3 FSB3" or "XMA1"
            || parent.Source.FileSystemPath is null && parent.AudioFormat == "AT3"
            ? null
            : parent.Source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        var stem = LatePlatformAudio.HasSupportedFileName(parent.FileName)
            ? LatePlatformAudio.GetSourceStem(parent.FileName)
            : Path.GetFileNameWithoutExtension(parent.FileName);

        var handheldFormat = parent.AudioFormat.ToUpperInvariant();
        var result = parent.AudioFormat is "KVAG" or "OTA" or "OGG" or "AMR" or "MP3" or "WAV" or "WMA"
            or "ADX" or "XA" or "VAG" or "PCM" or "SND" or "DEE" or "SMO" or "PS3 MP3" or "PS3 FSB3"
            or "XMA1" or "PSS" or "PMF" or "VID" or "SEQ"
            || handheldFormat is "SWAV" or "STRM" or "HWAS" or "DSP" or "AT3" or "WAV" or "WMA"
            ? ConvertResolved(parent, tempDir, stem, payload: data, cancellationToken: cancellationToken)
            : null;

        cancellationToken.ThrowIfCancellationRequested();
        if (parent.AudioFormat == "SEQ" && result is { Skipped: true })
        {
            throw new NotSupportedException(result.ErrorMessage ?? "Not a PSY-Q SEQ (pQES) song");
        }

        if (parent.AudioFormat == "SEQ" && result is { Success: false })
        {
            throw new InvalidDataException(result.ErrorMessage ?? "Failed to render PSY-Q SEQ song");
        }

        if (result is not { Success: true })
        {
            return null;
        }

        var wavPath = Path.Combine(tempDir, stem + ".wav");
        if (File.Exists(wavPath))
        {
            return wavPath;
        }

        var channelPath = Path.Combine(tempDir, stem, "ch00.wav");
        return File.Exists(channelPath) ? channelPath : null;
    }

    /// <summary>Auditions one original child using source cursors for supported XA, FSB3 and THAW XMA banks.</summary>
    /// <param name="sample">The original child ordinal and retained parent/companion identity.</param>
    /// <param name="tempDir">The existing request-owned preview destination.</param>
    /// <param name="vabSampleRate">The unchanged VAB-only override, ignored by other bank formats.</param>
    /// <param name="cancellationToken">Cancels cursor preparation and supported sample decoders.</param>
    /// <returns>The existing playable path, or null when the selected route produces no supported preview.</returns>
    private static string? ConvertSamplePreview(
        AudioSampleEntry sample,
        string tempDir,
        int vabSampleRate,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parentEntry = sample.Parent;

        var stem = LatePlatformAudio.HasSupportedFileName(parentEntry.FileName)
            ? LatePlatformAudio.GetSourceStem(parentEntry.FileName)
            : Path.GetFileNameWithoutExtension(parentEntry.FileName);
        if (parentEntry.AudioFormat is "FSB3" or "THAW XMA")
        {
            var result = ConvertResolved(parentEntry, tempDir, stem,
                bankSampleIndex: sample.SampleIndex, cancellationToken: cancellationToken);
            return result.OutputPath;
        }

        if (parentEntry.AudioFormat == "XA")
        {
            var result = ConvertResolved(parentEntry, tempDir, stem,
                bankSampleIndex: sample.SampleIndex, cancellationToken: cancellationToken);
            return result.Success ? Path.Combine(tempDir, $"{stem}_ch{sample.SampleIndex:D2}.wav") : null;
        }

        if ((parentEntry.AudioFormat is "VAB" or "KAT") && (sample.CueSheet is null || sample.CueIndex is null))
        {
            var result = ConvertResolved(parentEntry, tempDir, stem,
                sampleRate: parentEntry.AudioFormat == "VAB" ? vabSampleRate : 0,
                bankSampleIndex: sample.SampleIndex, cancellationToken: cancellationToken);
            return result.Success ? Path.Combine(tempDir, $"{stem}_{sample.SampleIndex:D3}.wav") : null;
        }

        var data = parentEntry.Source.ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();

        if (sample is { CueSheet: { } sheet, CueIndex: { } cueIndex })
        {
            return ConvertCueSamplePreview(parentEntry, sheet, data, stem, cueIndex, tempDir, cancellationToken);
        }

        return parentEntry.AudioFormat switch
        {
            "Zodiac SFX" => ZodiacSoundBank.ConvertSingleToWav(data, stem, sample.SampleIndex, tempDir),
            "VAB" => VabExtractor.ExtractSingleToWav(data, stem, sample.SampleIndex, tempDir, vabSampleRate),
            "KAT" => KatExtractor.ExtractSingleToWav(data, stem, sample.SampleIndex, tempDir),
            "GAX" when sample.GaxEntry is { } gax => ConvertGaxPreview(
                parentEntry.Source, data, gax, stem, tempDir, cancellationToken),
            _ => null
        };
    }

    /// <summary>Prepares one resolved cue while preserving cancellation instead of treating it as a missing cue.</summary>
    /// <param name="parent">The original VAB or KAT bank.</param>
    /// <param name="sheet">The resolved companion cue sheet.</param>
    /// <param name="bankData">The already-read bank bytes.</param>
    /// <param name="stem">The existing output stem.</param>
    /// <param name="cueIndex">The exact cue occurrence to extract.</param>
    /// <param name="tempDir">The preview's owned output directory.</param>
    /// <param name="cancellationToken">The preview and source lifetime token.</param>
    /// <returns>The prepared path, or null for an unsupported or unreadable cue.</returns>
    /// <exception cref="OperationCanceledException">The preview was canceled before or during extraction.</exception>
    private static string? ConvertCueSamplePreview(
        AudioFileEntry parent,
        AudioCueSheetBinding sheet,
        byte[] bankData,
        string stem,
        int cueIndex,
        string tempDir,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parent.AudioFormat is not ("VAB" or "KAT"))
        {
            return null;
        }

        try
        {
            var sheetData = sheet.Source.ReadBytes();
            cancellationToken.ThrowIfCancellationRequested();
            var path = SfxExtractor.ExtractSingleToWav(
                sheetData,
                stem,
                cueIndex,
                new SfxExtractor.SfxBankBytes(bankData, parent.AudioFormat),
                tempDir);
            cancellationToken.ThrowIfCancellationRequested();
            return path;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
