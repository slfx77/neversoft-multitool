using System.Text.Json;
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

    internal static void WriteRender(N64RomAudioRenderResult result, string outputPath,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        SourceSafeOutputFile.WriteTransactionally(outputPath, sourcePaths,
            temporaryPath => WavWriter.WritePcm16(temporaryPath,
                result.Rendered.SampleRateHz, result.Rendered.ChannelCount,
                result.Rendered.InterleavedPcm16, result.WavLoop), cancellationToken);
    }

    /// <summary>Streams prepared stereo with declared frame extent and literal sampler-loop metadata.</summary>
    internal static void WritePreparedRender(N64RomAudioPreparedRender prepared, string outputPath,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default)
    {
        WritePreparedRender(prepared, write =>
            SourceSafeOutputFile.WriteTransactionally(outputPath, sourcePaths, write, cancellationToken),
            cancellationToken);
    }

    /// <summary>Uses the existing single-output or captured-batch transaction without rebuilding protected-source state.</summary>
    /// <param name="prepared">The borrowed prepared reference render, consumed before the session callback returns.</param>
    /// <param name="writeTransaction">The existing source-protected publication action; ownership remains with its caller.</param>
    /// <param name="cancellationToken">The session's original linked publication token.</param>
    /// <remarks>Internal visibility lets publication-boundary tests wrap this same production writer without duplicating it.</remarks>
    internal static void WritePreparedRender(N64RomAudioPreparedRender prepared,
        Action<Action<string>> writeTransaction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        Pcm16WaveLoop? loop = prepared.WavLoop is { } value
            ? new Pcm16WaveLoop(value.StartSampleFrame, value.EndSampleFrameInclusive, value.PlayCount)
            : null;
        N64RomAudioCatalog.ValidateRenderedWavBounds(prepared.Plan.OutputSampleFrameCount,
            prepared.Playback.NearestWavRateHz, 2, loop is not null);
        writeTransaction(stage =>
        {
            using var output = File.Create(stage);
            WaveExporter.WritePcm16Blocks(output, prepared.Playback.NearestWavRateHz, 2,
                prepared.Plan.OutputSampleFrameCount,
                N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, cancellationToken), loop, cancellationToken);
        });
    }

    /// <summary>Publishes the original complete reference catalog through borrowed session and source-protection owners.</summary>
    /// <param name="session">The existing ROM session, retained and disposed by the caller.</param>
    /// <param name="outputDirectory">The original selected destination for WAVs and catalog metadata.</param>
    /// <param name="sourcePaths">The original protected inputs, captured once before output admission.</param>
    /// <param name="cancellationToken">The original job token checked before rows and completed-report publication.</param>
    /// <returns>The unchanged aggregate conversion result and fidelity notice.</returns>
    internal static AudioConvertResult ExportAll(N64RomAudioSession session, string outputDirectory,
        IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken = default) =>
        ExportAll(session, outputDirectory, sourcePaths, WritePreparedRender, cancellationToken);

    /// <summary>Runs the same whole-catalog export with a borrowed synchronous publication callback.</summary>
    /// <param name="session">The caller-owned original ROM session.</param>
    /// <param name="outputDirectory">The unchanged catalog and WAV destination.</param>
    /// <param name="sourcePaths">The unchanged protected-source plan.</param>
    /// <param name="publish">The production writer or a test wrapper around it; it must consume prepared data synchronously.</param>
    /// <param name="cancellationToken">The actual job token, including the final completed-report admission check.</param>
    /// <returns>The original aggregate result after completed-report publication.</returns>
    /// <exception cref="ArgumentNullException">The publication callback is null.</exception>
    /// <remarks>This internal seam permits deterministic failures after actual WAV publication; it adds no lifetime owner.
    /// The ordinary overload always supplies the same WritePreparedRender implementation.</remarks>
    internal static AudioConvertResult ExportAll(N64RomAudioSession session, string outputDirectory,
        IReadOnlyList<string?> sourcePaths,
        Action<N64RomAudioPreparedRender, Action<Action<string>>, CancellationToken> publish,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publish);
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
        var pendingJson = JsonSerializer.Serialize(new N64AudioPendingReport(1, "inProgress", FidelityNotice,
            catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason, entries, unavailable),
            N64AudioReportJsonContext.CamelCase.N64AudioPendingReport);
        SourceSafeOutputFile.WriteTransactionally(reportPath, sources,
            path => File.WriteAllText(path, pendingJson), cancellationToken);

        var written = 0;
        var failures = new List<N64AudioReportFailure>();
        N64AudioBatchOperation.Execute(entries.Count, (index, jobToken) =>
        {
            var entry = entries[index];
            if (!entry.IsPlayable)
            {
                return false;
            }

            session.ConsumePreparedRender(entry.Id, (prepared, token) =>
                publish(prepared, write =>
                    SourceSafeOutputFile.WriteTransactionally(destinations[index], sources, write, token), token),
                jobToken);
            return true;
        }, (index, attempt) =>
        {
            if (!attempt.IsSuccess)
            {
                failures.Add(new N64AudioReportFailure(entries[index].Id, attempt.Failure!.Message));
            }
            else if (attempt.Value)
            {
                written++;
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        var json = JsonSerializer.Serialize(new N64AudioCompletedReport(1,
            failures.Count == 0 ? "completed" : "completedWithFailures", FidelityNotice,
            catalog.Identity, catalog.HasPinnedCueMap, catalog.CueMapUnavailableReason,
            entries, written, unavailable, failures), N64AudioReportJsonContext.CamelCase.N64AudioCompletedReport);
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
