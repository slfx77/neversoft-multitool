// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Exports one fixed-view handset clip at its native playback frame times.</summary>
internal static class J2meRiderClipExporter
{
    /// <summary>Checks whether the source supplies a supported playback schedule.</summary>
    internal static bool CanExport(IJ2meRiderPoseSource source, int clipId) =>
        source.ClipExportSourcePaths is not null && source.GetClipTiming(clipId) is not null &&
        (!source.UsesMilliseconds || source.GetClipExportStepMilliseconds(clipId) is not null);

    internal static int Export(string path, IJ2meRiderPoseSource source, int clipId, bool mirror,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var authoredSteps = source.UsesMilliseconds ? source.GetClipExportStepMilliseconds(clipId) : null;
        if (source.ClipExportSourcePaths is not { } originals || source.GetClipTiming(clipId) is not { } timing ||
            (source.UsesMilliseconds && authoredSteps is null))
        {
            throw new InvalidDataException("The selected rider clip has no supported fixed-view export.");
        }

        var frames = authoredSteps is null
            ? PlanPhaseFrames(source, clipId, timing, token)
            : PlanStepFrames(source, clipId, timing, authoredSteps, token);
        TransactionalOutputFile.WriteTransactionally(path, originals, temporary =>
        {
            using var archive = ZipFile.Open(temporary, ZipArchiveMode.Create);
            var width = 0;
            var height = 0;
            for (var index = 0; index < frames.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var frame = frames[index];
                var image = source.RenderPlaybackFrame(clipId, frame.Phase, mirror, token);
                if (index == 0)
                {
                    (width, height) = (image.Width, image.Height);
                }
                else if (image.Width != width || image.Height != height)
                {
                    throw new InvalidDataException("The selected rider clip changes its playback canvas.");
                }

                var entry = archive.CreateEntry(FrameName(index), CompressionLevel.NoCompression);
                using var output = entry.Open();
                PngExporter.WriteAsync(image, output, token).GetAwaiter().GetResult();
            }

            WriteManifest(archive, clipId, mirror, timing, frames, token);
        }, token);
        return frames.Count;
    }

    private static List<(int Milliseconds, int Phase)> PlanPhaseFrames(IJ2meRiderPoseSource source, int clipId,
        J2meRiderClipTiming timing, CancellationToken token)
    {
        var lastMillisecond = timing.DurationMilliseconds - (timing.Loops ? 1 : 0);
        var frames = new List<(int Milliseconds, int Phase)>();
        int? previousPhase = null;
        for (var milliseconds = 0; milliseconds <= lastMillisecond; milliseconds++)
        {
            token.ThrowIfCancellationRequested();
            var (phase, _) = timing.Sample(milliseconds);
            if (phase == previousPhase)
            {
                continue;
            }

            RequireSupportedPhase(source, clipId, phase, milliseconds);
            frames.Add((milliseconds, phase));
            previousPhase = phase;
        }

        return frames;
    }

    private static List<(int Milliseconds, int Phase)> PlanStepFrames(IJ2meRiderPoseSource source, int clipId,
        J2meRiderClipTiming timing, IReadOnlyList<int> steps, CancellationToken token)
    {
        if (steps.Count == 0 || steps[0] != 0 ||
            (timing.Loops ? steps[^1] >= timing.DurationMilliseconds : steps[^1] != timing.DurationMilliseconds))
        {
            throw new InvalidDataException("The rider step times do not cover the declared playback interval.");
        }

        var frames = new List<(int Milliseconds, int Phase)>(steps.Count);
        foreach (var time in steps)
        {
            token.ThrowIfCancellationRequested();
            if (frames.Count > 0 && time <= frames[^1].Milliseconds)
            {
                throw new InvalidDataException("The rider step times are not strictly increasing.");
            }

            RequireSupportedPhase(source, clipId, time, time);
            frames.Add((time, time));
        }

        return frames;
    }

    private static void RequireSupportedPhase(IJ2meRiderPoseSource source, int clipId, int phase, int milliseconds)
    {
        if (!source.SupportsPhase(clipId, phase))
        {
            throw new InvalidDataException(FormattableString.Invariant(
                $"Rider clip {clipId} does not support phase {phase} at {milliseconds} ms."));
        }
    }

    private static string FrameName(int index) => FormattableString.Invariant($"step_{index:D3}.png");

    private static void WriteManifest(ZipArchive archive, int clipId, bool mirror, J2meRiderClipTiming timing,
        List<(int Milliseconds, int Phase)> frames, CancellationToken token)
    {
        using var output = archive.CreateEntry("animation.json").Open();
        using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        writer.WriteNumber("clipId", clipId);
        writer.WriteNumber("durationMilliseconds", timing.DurationMilliseconds);
        writer.WriteBoolean("mirror", mirror);
        writer.WriteString("playback", timing.Loops ? "loop" : "hold");
        writer.WriteStartArray("frames");
        for (var index = 0; index < frames.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var frame = frames[index];
            writer.WriteStartObject();
            writer.WriteString("file", FrameName(index));
            writer.WriteNumber("timeMilliseconds", frame.Milliseconds);
            writer.WriteNumber("phase", frame.Phase);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
