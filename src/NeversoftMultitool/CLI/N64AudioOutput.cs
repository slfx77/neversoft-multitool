using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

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

    /// <summary>Streams loop-free prepared stereo while preserving the original materialized sampler-loop writer.</summary>
    internal static void WritePreparedRender(N64RomAudioPreparedRender prepared, string outputPath,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default)
    {
        WritePreparedRender(prepared, write =>
            SourceSafeOutputFile.WriteTransactionally(outputPath, sourcePaths, write, cancellationToken),
            cancellationToken);
    }

    /// <summary>Uses the existing single-output or captured-batch transaction without rebuilding protected-source state.</summary>
    private static void WritePreparedRender(N64RomAudioPreparedRender prepared,
        Action<Action<string>> writeTransaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.WavLoop is not null)
        {
            var rendered = N64SoundToolsEffectPcmRenderer.RenderPrepared(prepared.DecodedMono, prepared.Playback,
                prepared.Plan, cancellationToken);
            writeTransaction(stage => WavWriter.WritePcm16(stage, rendered.SampleRateHz,
                rendered.ChannelCount, rendered.InterleavedPcm16, prepared.WavLoop));
            return;
        }

        N64RomAudioCatalog.ValidateRenderedWavBounds(prepared.Plan.OutputSampleFrameCount,
            prepared.Playback.NearestWavRateHz, 2, false);
        writeTransaction(stage =>
        {
            using var output = File.Create(stage);
            WaveExporter.WritePcm16Blocks(output, prepared.Playback.NearestWavRateHz, 2,
                N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared.DecodedMono, prepared.Playback,
                    prepared.Plan, cancellationToken), cancellationToken);
        });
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
                session.ConsumePreparedRender(entry.Id, (prepared, token) =>
                    WritePreparedRender(prepared, write =>
                        SourceSafeOutputFile.WriteTransactionally(destinations[index], sources, write, token), token),
                    cancellationToken);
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
