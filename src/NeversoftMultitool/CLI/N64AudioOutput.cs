using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Shared CLI/GUI publication adapter. Core resolves and renders; this adapter
///     reuses source-safe replacement without giving Core a CLI dependency.
/// </summary>
internal static class N64AudioOutput
{
    internal const string FidelityNotice =
        "Isolated N64 effect/fixed-cue reference render; not music or runtime playback. " +
        "Static pitch is represented by the WAV rate. Positional/voice/handle state, " +
        "native RSP resampling and unknown runtime cue controls are not applied. " +
        "Preview plays the finite WAV once; exported smpl metadata retains supported loops.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static void WriteRender(N64RomAudioRenderResult result, string outputPath,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        SourceSafeOutputFile.WriteTransactionally(outputPath, sourcePaths,
            temporaryPath => WavWriter.WritePcm16(temporaryPath,
                result.Rendered.SampleRateHz, result.Rendered.ChannelCount,
                result.Rendered.InterleavedPcm16, result.WavLoop), cancellationToken);
    }

    internal static AudioConvertResult ExportAll(N64RomAudioSession session, string outputDirectory,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default)
    {
        var catalog = session.GetCatalog(cancellationToken);
        var entries = session.Enumerate(cancellationToken);
        var sources = SourceSafeOutputFile.PrepareSources(sourcePaths, cancellationToken);
        var destinations = entries.Select(entry => ResolveOutputPath(outputDirectory, entry.OutputRelativePath))
            .ToArray();
        var reportPath = Path.Combine(outputDirectory, "catalog.json");
        // Check the entire fixed output set before the first publication. A
        // normal cancelled batch may retain already completed WAVs, never a
        // partially written current WAV or a misleading completed catalog.
        sources.RejectAliases(reportPath);
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries[index].IsPlayable)
            {
                sources.RejectAliases(destinations[index]);
            }
        }

        var unavailable = entries.Count(static entry => !entry.IsPlayable);
        // Replace a previous completed report before modifying any WAV. If
        // cancellation interrupts a repeated export, the old completion claim
        // must not remain beside a mixture of old and newly completed files.
        var pendingJson = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            CompletionState = "inProgress",
            Scope = FidelityNotice,
            catalog.Identity,
            catalog.HasPinnedCueMap,
            catalog.CueMapUnavailableReason,
            Entries = entries,
            UnavailableEntries = unavailable
        }, JsonOptions);
        SourceSafeOutputFile.WriteTransactionally(reportPath, sources,
            path => File.WriteAllText(path, pendingJson), cancellationToken);

        var written = 0;
        var failures = new List<object>();
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            if (!entry.IsPlayable)
            {
                continue;
            }

            try
            {
                var result = session.Render(entry.Id, cancellationToken);
                SourceSafeOutputFile.WriteTransactionally(destinations[index], sources,
                    temporaryPath => WavWriter.WritePcm16(temporaryPath,
                        result.Rendered.SampleRateHz, result.Rendered.ChannelCount,
                        result.Rendered.InterleavedPcm16, result.WavLoop), cancellationToken);
                written++;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                                           or UnauthorizedAccessException or NotSupportedException
                                           or ArgumentException or OverflowException)
            {
                failures.Add(new { entry.Id, Error = ex.Message });
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            CompletionState = failures.Count == 0 ? "completed" : "completedWithFailures",
            Scope = FidelityNotice,
            catalog.Identity,
            catalog.HasPinnedCueMap,
            catalog.CueMapUnavailableReason,
            Entries = entries,
            SamplesWritten = written,
            UnavailableEntries = unavailable,
            Failures = failures
        }, JsonOptions);
        SourceSafeOutputFile.WriteTransactionally(reportPath, sources,
            path => File.WriteAllText(path, json), cancellationToken);
        return new AudioConvertResult
        {
            Success = failures.Count == 0,
            SamplesWritten = written,
            ErrorMessage = failures.Count == 0
                ? null
                : $"{failures.Count} N64 reference renders failed; see catalog.json.",
            Notice =
                $"{written} reference WAVs; {unavailable} unavailable rows retained in catalog.json. {FidelityNotice}"
        };
    }

    internal static string ResolveOutputPath(string outputDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)
                                                    || relativePath.Contains('\\') || relativePath.Contains(':')
                                                    || relativePath.Split('/').Any(static segment =>
                                                        segment is "" or "." or ".."))
        {
            throw new InvalidDataException("Invalid N64 audio catalog output path.");
        }

        var root = Path.GetFullPath(outputDirectory);
        var destination = Path.GetFullPath(Path.Combine(root, relativePath));
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(prefix, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            throw new InvalidDataException("N64 audio output escaped its selected directory.");
        }

        return destination;
    }
}
