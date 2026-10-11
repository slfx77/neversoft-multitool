using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Shared MIDI WAV/metadata export for loose files and archive entries.</summary>
internal static class MidiAudio
{
    public const string AuditionNotice =
        "SoundFont audition; instruments depend on the selected bank. Source duration excludes instrument releases.";

    public const string Policy =
        "Portable SoundFont audition; source-relative MIDI timing, original event order and metadata retained. SMPTE offset does not add leading silence. Reverb/chorus disabled. The synth uses internal render blocks. Sustain/sostenuto and held notes release after the final source event; rendering continues until every voice finishes, with a 120-second bound that fails instead of truncating. Requested and actual preset selections are recorded, including SoundFont substitutions. Original handset samples and speaker response are not encoded in MIDI.";

    public static bool IsCandidate(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi")
        {
            return true;
        }

        if (!MobileAudioFormatSupport.NeedsContentProbe(path))
        {
            return false;
        }

        try
        {
            using var input = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return input.ReadAtLeast(magic, 4, false) == 4 && StandardMidiFile.HasMagic(magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static TransactionalOutputFile.PreparedSources Preflight(IEnumerable<AssetSource> inputs,
        IEnumerable<string> destinations, MidiRenderOptions options, CancellationToken token = default)
    {
        var outputs = destinations.ToArray();
        var paths = inputs
            .Select(source => source.FileSystemPath ?? (source as ArchiveAssetSource)?.Backend.ArchivePath)
            .Concat([options.LibraryPath, options.SoundFontPath]).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path!));
        var originals = new HashSet<string>(paths,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var directory in originals.Select(Path.GetDirectoryName).Distinct().ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (directory == null || !Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                originals.Add(path);
                if (originals.Count > 16384)
                {
                    throw new InvalidDataException("MIDI source protection exceeds 16,384 files.");
                }
            }
        }

        if (originals.Sum(path => File.Exists(path) ? new FileInfo(path).Length : 0) > 512L * 1024 * 1024)
        {
            throw new InvalidDataException("MIDI source protection inventory exceeds 512 MiB.");
        }

        var prepared = TransactionalOutputFile.PrepareSources(originals, token);
        foreach (var output in outputs)
        {
            token.ThrowIfCancellationRequested();
            prepared.RejectAliases(output);
        }

        return prepared;
    }

    /// <summary>Renders the unchanged score into a bounded private PCM snapshot before publishing WAV and JSON.</summary>
    /// <param name="source">The borrowed original score; its caller retains source and archive ownership.</param>
    /// <param name="stem">The original validated output filename stem.</param>
    /// <param name="outputDirectory">The existing alias-protected destination directory.</param>
    /// <param name="options">The existing library and SoundFont choices, or the current configured defaults.</param>
    /// <param name="sequenceIndex">The original optional independent MIDI sequence selection.</param>
    /// <param name="token">Cancels existing parsing/rendering/publication and the bounded snapshot writes.</param>
    /// <returns>The existing conversion result after snapshot retirement; WAV publication still precedes JSON.</returns>
    /// <remarks>
    ///     The parser, synthesis, tails, PCM quantization, source protection and JSON schema are unchanged.
    ///     Shared retains generated PCM in a delete-on-close file rather than a complete in-memory soundtrack.
    ///     Encoded score, manifest and renderer allocations remain under their existing limits. Ordinary failures
    ///     retain the existing result policy; a failure with a retryable snapshot owner propagates unchanged so
    ///     the caller can retain AudioSourceInput.GetRetirement before releasing its source lease. Snapshot
    ///     retirement preserves an active failure and records an already completed result in its existing Data keys.
    /// </remarks>
    public static AudioConvertResult ConvertToWav(AssetSource source, string stem, string outputDirectory,
        MidiRenderOptions? options = null, int? sequenceIndex = null, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.IndexOfAny(['/', '\\', ':']) >= 0
                || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Output stem must be a file name without path components.", nameof(stem));
            }

            options ??= MidiRenderOptions.FromSettings();
            if (string.IsNullOrWhiteSpace(options.LibraryPath) || string.IsNullOrWhiteSpace(options.SoundFontPath))
            {
                throw new NotSupportedException(
                    "Select a FluidSynth library and SoundFont in Settings, or supply --midi-library and --midi-soundfont to audio.");
            }

            var library = Path.GetFullPath(options.LibraryPath);
            var font = Path.GetFullPath(options.SoundFontPath);
            if (source is ArchiveAssetSource { Entry.Size: > StandardMidiFile.MaximumBytes })
            {
                throw new InvalidDataException("MIDI input exceeds four MiB.");
            }

            using var original = source.FileSystemPath is { } sourcePath ? File.OpenRead(sourcePath) : null;
            if (original?.Length > StandardMidiFile.MaximumBytes)
            {
                throw new InvalidDataException("MIDI input exceeds four MiB.");
            }

            byte[] bytes;
            if (original != null)
            {
                bytes = new byte[checked((int)original.Length)];
                original.ReadExactly(bytes);
                if (original.ReadByte() != -1)
                {
                    throw new InvalidDataException("MIDI source changed while reading.");
                }
            }
            else
            {
                bytes = source.ReadBytes();
            }

            var midi = StandardMidiFile.Parse(bytes, token);
            FluidSynthMidiRenderer.Validate(midi, sequenceIndex);
            var wavPath = Path.Combine(outputDirectory, stem + ".wav");
            var jsonPath = Path.Combine(outputDirectory, stem + ".json");
            var prepared = Preflight([source], [wavPath, jsonPath], options, token);
            var fontHash = HashFile(font);
            var libraryHash = HashFile(library);
            // The synchronous producer assigns metadata before Shared admits the completed snapshot.
            FluidSynthMidiRenderer.Result rendered = null!;
            var maximumPcmBytes = (long)FluidSynthMidiRenderer.SampleRate *
                (FluidSynthMidiRenderer.MaximumSongSeconds + FluidSynthMidiRenderer.MaximumReleaseSeconds) *
                2 * sizeof(short);
            var pcm = SeekableInputSnapshot.CreateGenerated((output, cancellationToken) =>
            {
                rendered = FluidSynthMidiRenderer.Render(midi, output, library, font, sequenceIndex,
                    cancellationToken);
            }, maximumPcmBytes, token);
            Exception? failure = null;
            AudioConvertResult? conversionResult = null;
            try
            {
                var manifest = new MidiAudioManifest(source.DisplayName, Hash(bytes), library, libraryHash, font, fontHash,
                    rendered, pcm.Sha256, midi, Policy);
                using var json = new ManifestStream();
                JsonSerializer.Serialize(json, manifest, MidiAudioJsonContext.Default.MidiAudioManifest);
                token.ThrowIfCancellationRequested();
                // Validate the complete two-file output plan before the first write.
                prepared.RejectAliases(wavPath);
                prepared.RejectAliases(jsonPath);
                TransactionalOutputFile.WriteTransactionally(wavPath, prepared, temporary =>
                {
                    using var output = File.Create(temporary);
                    WavWriter.WritePcm16Header(output, rendered.Rate, 2, rendered.Frames);
                    pcm.Stream.CopyTo(output, 64 * 1024);
                }, token);
                TransactionalOutputFile.WriteTransactionally(jsonPath, prepared, temporary =>
                {
                    using var output = File.Create(temporary);
                    json.Position = 0;
                    json.CopyTo(output);
                }, token);
                var substitutions = rendered.PresetSelections.Count(preset => preset.Substituted);
                return conversionResult = new AudioConvertResult
                {
                    Success = true,
                    SamplesWritten = 1,
                    Notice = AuditionNotice + (substitutions == 0
                        ? ""
                        : $" {substitutions} preset substitution(s) recorded in the JSON manifest.")
                };
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                AudioSourceInput.RetireSnapshot(pcm, failure, conversionResult);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException
                                       or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                                       or ExternalException)
        {
            // Never discard a failed snapshot owner behind an ordinary result with only a message.
            if (AudioSourceInput.GetRetirement(ex) is not null)
            {
                throw;
            }
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class ManifestStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("MIDI manifest exceeds 128 MiB.");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("MIDI manifest exceeds 128 MiB.");
            }

            base.Write(buffer, offset, count);
        }
    }
}
