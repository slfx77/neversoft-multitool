using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Exports one THPS4 GBA clip as glTF <b>morph targets</b>, the same contract
///     as THPS2's skater and THPS3's rider: every pose frame stores the animated
///     part's complete vertex set, the clip's tick→frame remap names one frame per
///     tick, and the clip's distinct poses become the mesh's targets with the tick
///     sequence as a weights track. Named pros start in the clip's first pose.
///     <para>
///         <b>One clip per document</b> — a weights track addresses every target
///         of the mesh. Clips are anonymous: THPS4 carries no tricks.bin dispatcher, so
///         names are <c>anim_N</c>.
///     </para>
///     <para>
///         <b>The rigid parts translate but do not rotate.</b> Their per-frame
///         rotation is undecoded (see <see cref="GbaThps4RiderModel" />), so across a
///         clip the head and deck move to the right place with the wrong orientation.
///         Frame 0 is nearly identity — the deck's three fields are 0.4°/0°/0.4° — so
///         the static export is faithful, but no frame in the pool has both parts
///         within ±5°, so an animated export is not.
///     </para>
///     <para>
///         <see cref="TicksPerSecond" /> is an explicit export policy: the remap
///         is read at one tick per hardware frame (59.7275 Hz, kept exact as 60). No
///         loop or transition rule is decoded and none is emitted.
///     </para>
/// </summary>
internal static class GbaThps4RiderAnimatedWriter
{
    public const float TicksPerSecond = 60f;

    /// <summary>
    ///     Populates geometry plus one clip's morph targets and weights. Returns
    ///     false when the clip cannot be exported, having added NOTHING — the
    ///     caller then populates the plain static document instead.
    /// </summary>
    public static bool TryPopulate(ModelDocument document, GbaThps4RiderNativeSource native, int clipIndex)
    {
        GbaThps4RiderModel.ModelInfo model;
        try
        {
            model = GbaThps4RiderGeometryWriter.Locate(native);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        return TryPopulate(document, model, clipIndex, GbaThps4RiderGeometryWriter.TexturePage(native, model),
            native: native);
    }

    /// <summary>
    ///     Uses a validated standalone payload and explicit tick rate. Zodiac inspection starts at the first mapped
    ///     pose and holds each mapped pose until its next tick.
    /// </summary>
    internal static bool TryPopulate(ModelDocument document, GbaThps4RiderModel.ModelInfo model,
        int clipIndex, GbaRiderPage? texturePage = null, float ticksPerSecond = TicksPerSecond,
        Func<int, Vector3[]>? poseReader = null, IReadOnlyList<GbaThps4RiderModel.Face>? selectedFaces = null,
        GbaThps4RiderNativeSource? native = null, bool preserveTickHolds = false)
    {
        if (!float.IsFinite(ticksPerSecond) || ticksPerSecond <= 0)
        {
            return false;
        }

        var clips = GbaThps4RiderModel.ReadClips(model);
        if (clipIndex < 0 || clipIndex >= clips.Count || clips[clipIndex].TickCount == 0)
        {
            return false;
        }

        var ticks = GbaThps4RiderModel.ClipFrames(model, clips[clipIndex]);
        var initial = native?.Pro is not null || preserveTickHolds ? ticks[0] : 0;
        var basePose = poseReader?.Invoke(initial) ?? GbaThps4RiderGeometryWriter.PoseOf(model, initial);

        // Targets are keyed by POSE, not by frame: a hold reuses one target, and a
        // frame whose pose IS the base contributes none (an all-zero target would
        // be dropped on write and shift every later target's index).
        var targetOfFrame = new Dictionary<int, int>();
        var targetOfPose = new Dictionary<string, int>(StringComparer.Ordinal);
        var frames = new List<int>();
        var deltas = new List<Vector3[]>();
        foreach (var frame in ticks.Distinct())
        {
            var pose = poseReader?.Invoke(frame) ?? GbaThps4RiderGeometryWriter.PoseOf(model, frame);
            var delta = new Vector3[pose.Length];
            var moved = false;
            for (var i = 0; i < pose.Length; i++)
            {
                delta[i] = pose[i] - basePose[i];
                moved |= delta[i] != Vector3.Zero;
            }

            if (!moved)
            {
                continue;
            }

            var key = string.Join(';', delta.Select(static d => $"{d.X},{d.Y},{d.Z}"));
            if (!targetOfPose.TryGetValue(key, out var target))
            {
                target = frames.Count;
                targetOfPose[key] = target;
                frames.Add(frame);
                deltas.Add(delta);
            }

            targetOfFrame[frame] = target;
        }

        var name = ClipName(clipIndex);
        GbaThps4RiderGeometryWriter.Populate(document, model, texturePage,
            frames.Count == 0 ? null : new GbaMorphTargets([.. frames], [.. deltas], name),
            poseReader, selectedFaces, native, basePose);

        // A clip that never leaves the base pose has no motion to express.
        if (frames.Count == 0)
        {
            return true;
        }

        var times = new float[ticks.Length];
        var weights = new float[ticks.Length * frames.Count];
        for (var tick = 0; tick < ticks.Length; tick++)
        {
            times[tick] = tick / ticksPerSecond;
            if (targetOfFrame.TryGetValue(ticks[tick], out var target))
            {
                weights[tick * frames.Count + target] = 1f;
            }
        }

        document.Animations.Add(new ModelAnimation
        {
            Name = name,
            MorphChannel = new ModelMorphChannel
            {
                MeshIndex = document.Meshes.Count - 1,
                TargetCount = frames.Count,
                Times = times,
                Weights = weights,
                Interpolation = preserveTickHolds ? ModelAnimationInterpolation.Step : ModelAnimationInterpolation.Linear
            }
        });
        return true;
    }

    public static string ClipName(int clipIndex)
    {
        return $"anim_{clipIndex}";
    }
}
