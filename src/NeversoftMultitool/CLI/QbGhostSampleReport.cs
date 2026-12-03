// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.CLI;

/// <summary>Reports world samples and, when supplied with frame deltas, the original branch clock.</summary>
internal static class QbGhostSampleReport
{
    internal static void Write(Utf8JsonWriter writer, DhjWiiGhostReplay replay, DhjWiiGhostModel? model,
        DhjWiiGhostClips? clips, float[] sampleTimes, float[] frameDeltas, CancellationToken token)
    {
        var frames = frameDeltas.Length == 0 ? null : AdvanceFrames(replay, clips!, frameDeltas, token);
        var updates = frames is null
            ? SamplePlacements(replay, sampleTimes, token)
            : frames.Select(static frame => frame.Pose).ToArray();
        var scene = model is null ? null : new DhjWiiGhostScene(model, updates, token,
            frames is null ? null : (clips!.Rig, frames));

        writer.WriteStartArray("samples");
        for (var i = 0; i < updates.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var sample = updates[i];
            var m = sample.Transform;
            writer.WriteStartObject();
            writer.WriteNumber("tick", sample.Tick);
            writer.WriteNumber("timeSeconds", sample.TimeSeconds);
            writer.WriteNumber("ghostDistance", sample.GhostDistance);
            writer.WriteString("animationChecksum", Hex(sample.AnimationChecksum));
            WriteVector(writer, "position", m.Translation);
            writer.WriteStartObject("basis");
            WriteVector(writer, "x", new Vector3(m.M11, m.M12, m.M13));
            WriteVector(writer, "y", new Vector3(m.M21, m.M22, m.M23));
            WriteVector(writer, "z", new Vector3(m.M31, m.M32, m.M33));
            writer.WriteEndObject();
            if (scene is not null && (frames is null || frames[i].AnimationBranches.Count != 0))
            {
                var bounds = scene.MeasureBounds(i, token);
                writer.WriteStartObject(frames is null ? "actorBindBounds" : "actorPoseBounds");
                WriteVector(writer, "minimum", bounds.Minimum);
                WriteVector(writer, "maximum", bounds.Maximum);
                writer.WriteEndObject();
            }
            if (frames is not null)
            {
                WriteBranches(writer, frames[i]);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static DhjWiiGhostPoseSample[] SamplePlacements(DhjWiiGhostReplay replay, float[] times,
        CancellationToken token)
    {
        var playback = new DhjWiiGhostPlayback(replay);
        var updates = new DhjWiiGhostPoseSample[times.Length];
        for (var i = 0; i < times.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!playback.TryAdvance(times[i], out updates[i]))
            {
                throw new ArgumentException("The sample list contains updates past the ghost's final tick.");
            }
        }
        return updates;
    }

    private static DhjWiiGhostFrameSample[] AdvanceFrames(DhjWiiGhostReplay replay, DhjWiiGhostClips clips,
        float[] deltas, CancellationToken token)
    {
        var playback = new DhjWiiGhostFramePlayback(replay, clips.Clips, clips.DefaultFallback);
        var updates = new DhjWiiGhostFrameSample[deltas.Length];
        for (var i = 0; i < deltas.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!playback.TryAdvance(deltas[i], out updates[i]))
            {
                throw new ArgumentException("The frame intervals continue past the ghost's final tick.");
            }
        }
        return updates;
    }

    private static void WriteBranches(Utf8JsonWriter writer, DhjWiiGhostFrameSample frame)
    {
        writer.WriteNumber("deltaSeconds", frame.DeltaSeconds);
        writer.WriteBoolean("animationTreeSuspended", frame.TreeSuspended);
        writer.WriteStartArray("animationBranches");
        var previousRetention = 0f;
        foreach (var branch in frame.AnimationBranches)
        {
            writer.WriteStartObject();
            writer.WriteString("cueChecksum", Hex(branch.Cue));
            writer.WriteNumber("startTick", branch.StartTick);
            writer.WriteNumber("progressSeconds", branch.Progress);
            writer.WriteNumber("retention", branch.Retention);
            writer.WriteNumber("blendFromPrevious", 1f - previousRetention);
            if (branch.Source is { } source && branch.ClipSeconds is { } seconds)
            {
                writer.WriteString("sourceAssetChecksum", Hex(source.Asset));
                writer.WriteNumber("sampleSeconds", seconds);
            }
            writer.WriteEndObject();
            previousRetention = branch.Retention;
        }
        writer.WriteEndArray();
    }

    internal static void WriteVector(Utf8JsonWriter writer, string name, Vector3 value)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }

    private static string Hex(uint value) => value.ToString("X8", CultureInfo.InvariantCulture);
}
