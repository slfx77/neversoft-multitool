using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record MidiRenderOptions(string? LibraryPath, string? SoundFontPath)
{
    public static MidiRenderOptions FromSettings() => new(UserSettings.FluidSynthLibraryPath, UserSettings.MidiSoundFontPath);

    public string CacheIdentity => $"{Identity(LibraryPath)}|{Identity(SoundFontPath)}";

    private static string Identity(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "unconfigured";
        try
        {
            var file = new FileInfo(path);
            return $"{file.FullName}:{(file.Exists ? file.Length : -1)}:{file.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return path; }
    }
}

/// <summary>Shared MIDI WAV/metadata export for loose files and archive entries.</summary>
internal static class MidiAudio
{
    public const string AuditionNotice = "SoundFont audition; instruments depend on the selected bank. Source duration excludes instrument releases.";
    public const string Policy = "Portable SoundFont audition; source-relative MIDI timing, original event order and metadata retained. SMPTE offset does not add leading silence. Reverb/chorus disabled. The synth uses internal render blocks. Sustain/sostenuto and held notes release after the final source event; rendering continues until every voice finishes, with a 120-second bound that fails instead of truncating. Requested and actual preset selections are recorded, including SoundFont substitutions. Original handset samples and speaker response are not encoded in MIDI.";

    public static bool IsCandidate(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi") return true;
        if (!MobileAudioFormatSupport.NeedsContentProbe(path)) return false;
        try
        {
            using var input = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return input.ReadAtLeast(magic, 4, false) == 4 && StandardMidiFile.HasMagic(magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static TransactionalOutputFile.PreparedSources Preflight(IEnumerable<AssetSource> inputs,
        IEnumerable<string> destinations, MidiRenderOptions options, CancellationToken token = default)
    {
        var outputs = destinations.ToArray();
        var paths = inputs.Select(source => source.FileSystemPath ?? (source as ArchiveAssetSource)?.Backend.ArchivePath)
            .Concat([options.LibraryPath, options.SoundFontPath]).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => Path.GetFullPath(path!));
        var originals = new HashSet<string>(paths, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var directory in originals.Select(Path.GetDirectoryName).Distinct().ToArray())
        {
            token.ThrowIfCancellationRequested();
            if (directory == null || !Directory.Exists(directory)) continue;
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                originals.Add(path);
                if (originals.Count > 16384) throw new InvalidDataException("MIDI source protection exceeds 16,384 files.");
            }
        }
        if (originals.Sum(path => File.Exists(path) ? new FileInfo(path).Length : 0) > 512L * 1024 * 1024)
            throw new InvalidDataException("MIDI source protection inventory exceeds 512 MiB.");
        var prepared = TransactionalOutputFile.PrepareSources(originals, token);
        foreach (var output in outputs) { token.ThrowIfCancellationRequested(); prepared.RejectAliases(output); }
        return prepared;
    }

    public static AudioConvertResult ConvertToWav(AssetSource source, string stem, string outputDirectory,
        MidiRenderOptions? options = null, int? sequenceIndex = null, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.IndexOfAny(['/', '\\', ':']) >= 0
                || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Output stem must be a file name without path components.", nameof(stem));
            options ??= MidiRenderOptions.FromSettings();
            if (string.IsNullOrWhiteSpace(options.LibraryPath) || string.IsNullOrWhiteSpace(options.SoundFontPath))
                throw new NotSupportedException("Select a FluidSynth library and SoundFont in Settings, or supply --midi-library and --midi-soundfont to audio.");
            var library = Path.GetFullPath(options.LibraryPath);
            var font = Path.GetFullPath(options.SoundFontPath);
            if (source is ArchiveAssetSource archive && archive.Entry.Size > StandardMidiFile.MaximumBytes)
                throw new InvalidDataException("MIDI input exceeds four MiB.");
            using var original = source.FileSystemPath is { } sourcePath ? File.OpenRead(sourcePath) : null;
            if (original?.Length > StandardMidiFile.MaximumBytes) throw new InvalidDataException("MIDI input exceeds four MiB.");
            byte[] bytes;
            if (original != null)
            {
                bytes = new byte[checked((int)original.Length)]; original.ReadExactly(bytes);
                if (original.ReadByte() != -1) throw new InvalidDataException("MIDI source changed while reading.");
            }
            else bytes = source.ReadBytes();
            var midi = StandardMidiFile.Parse(bytes, token);
            FluidSynthMidiRenderer.Validate(midi, sequenceIndex);
            var wavPath = Path.Combine(outputDirectory, stem + ".wav");
            var jsonPath = Path.Combine(outputDirectory, stem + ".json");
            var prepared = Preflight([source], [wavPath, jsonPath], options, token);
            var fontHash = HashFile(font); var libraryHash = HashFile(library);
            using var pcm = new MemoryStream();
            var rendered = FluidSynthMidiRenderer.Render(midi, pcm, library, font, sequenceIndex, token);
            var manifest = new MidiAudioManifest(source.DisplayName, Hash(bytes), library, libraryHash, font, fontHash,
                rendered, Hash(pcm.GetBuffer().AsSpan(0, checked((int)pcm.Length))), midi, Policy);
            using var json = new ManifestStream();
            JsonSerializer.Serialize(json, manifest, MidiAudioJsonContext.Default.MidiAudioManifest);
            token.ThrowIfCancellationRequested();
            // Validate the complete two-file output plan before the first write.
            prepared.RejectAliases(wavPath); prepared.RejectAliases(jsonPath);
            TransactionalOutputFile.WriteTransactionally(wavPath, prepared, temporary =>
            {
                using var output = File.Create(temporary);
                WavWriter.WritePcm16Header(output, rendered.Rate, 2, rendered.Frames);
                pcm.Position = 0; pcm.CopyTo(output);
            }, token);
            TransactionalOutputFile.WriteTransactionally(jsonPath, prepared, temporary =>
            {
                using var output = File.Create(temporary); json.Position = 0; json.CopyTo(output);
            }, token);
            var substitutions = rendered.PresetSelections.Count(preset => preset.Substituted);
            return new AudioConvertResult { Success = true, SamplesWritten = 1,
                Notice = AuditionNotice + (substitutions == 0 ? "" : $" {substitutions} preset substitution(s) recorded in the JSON manifest.") };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                  or ArgumentException or NotSupportedException or OverflowException
                                  or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or ExternalException)
        { return new AudioConvertResult { ErrorMessage = ex.Message }; }
    }

    private static string HashFile(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class ManifestStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > 128 * 1024 * 1024) throw new InvalidDataException("MIDI manifest exceeds 128 MiB.");
            base.Write(buffer);
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > 128 * 1024 * 1024) throw new InvalidDataException("MIDI manifest exceeds 128 MiB.");
            base.Write(buffer, offset, count);
        }
    }
}

internal sealed record MidiAudioManifest(string Source, string SourceSha256, string Library, string LibrarySha256,
    string SoundFont, string SoundFontSha256, FluidSynthMidiRenderer.Result Render, string PcmSha256,
    StandardMidiFile Midi, string Policy);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MidiAudioManifest))]
internal sealed partial class MidiAudioJsonContext : JsonSerializerContext;
