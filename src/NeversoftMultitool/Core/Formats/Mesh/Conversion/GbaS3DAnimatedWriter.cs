using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Exports one THUG / THUG2 / Sk8land clip as glTF <b>morph targets</b>, the
///     contract every GBA rider in this codebase uses: each pose frame stores the
///     animated part's complete vertex set, so the clip's distinct poses become
///     the mesh's targets and its frames a weights track.
///     <para>
///         This generation's clips index the pose pool <b>directly</b> — there
///         is no tick→frame remap, and the table is an exact contiguous partition of
///         the pool. Clips are anonymous (no tricks.bin dispatcher), so names are
///         <c>anim_N</c>.
///     </para>
///     <para>
///         The static parts translate but do not rotate: the five bytes beside
///         each translation are undecoded (see <see cref="GbaS3DModel" />), so a clip
///         moves them to the right place with the wrong orientation.
///     </para>
///     <para>
///         <see cref="FramesPerSecond" /> is an explicit export policy — one
///         pose per hardware frame (59.7275 Hz, kept exact as 60). No loop or
///         transition rule is decoded and none is emitted.
///     </para>
/// </summary>
internal static class GbaS3DAnimatedWriter
{
    public const float FramesPerSecond = 60f;

    /// <summary>
    ///     Populates geometry plus one clip's morph targets and weights. Returns
    ///     false when the clip cannot be exported, having added NOTHING — the
    ///     caller then populates the plain static document instead.
    /// </summary>
    public static bool TryPopulate(ModelDocument document, GbaS3DNativeSource native, int clipIndex)
    {
        GbaS3DModel.ModelInfo model;
        try
        {
            model = GbaS3DGeometryWriter.Locate(native);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        var clips = GbaS3DModel.ReadClips(model);
        if (clipIndex < 0 || clipIndex >= clips.Count || clips[clipIndex].FrameCount == 0)
        {
            return false;
        }

        var frames = GbaS3DModel.ClipFrames(clips[clipIndex]);
        var basePose = GbaS3DGeometryWriter.PoseOf(model, frames[0]);

        // Targets are keyed by POSE: a hold reuses one, and a frame whose pose IS
        // the base contributes none (an all-zero target would be dropped on write
        // and shift every later index).
        var targetOfFrame = new Dictionary<int, int>();
        var targetOfPose = new Dictionary<string, int>(StringComparer.Ordinal);
        var targetFrames = new List<int>();
        var deltas = new List<Vector3[]>();
        foreach (var frame in frames.Distinct())
        {
            var pose = GbaS3DGeometryWriter.PoseOf(model, frame);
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
                target = targetFrames.Count;
                targetOfPose[key] = target;
                targetFrames.Add(frame);
                deltas.Add(delta);
            }

            targetOfFrame[frame] = target;
        }

        var name = ClipName(clipIndex);
        GbaS3DGeometryWriter.Populate(document, native, model, basePose,
            targetFrames.Count == 0
                ? null
                : new GbaMorphTargets([.. targetFrames], [.. deltas], name));

        if (targetFrames.Count == 0)
        {
            return true;
        }

        var times = new float[frames.Length];
        var weights = new float[frames.Length * targetFrames.Count];
        for (var i = 0; i < frames.Length; i++)
        {
            times[i] = i / FramesPerSecond;
            if (targetOfFrame.TryGetValue(frames[i], out var target))
            {
                weights[i * targetFrames.Count + target] = 1f;
            }
        }

        document.Animations.Add(new ModelAnimation
        {
            Name = name,
            MorphChannel = new ModelMorphChannel
            {
                MeshIndex = document.Meshes.Count - 1,
                TargetCount = targetFrames.Count,
                Times = times,
                Weights = weights
            }
        });
        return true;
    }

    public static string ClipName(int clipIndex)
    {
        return $"anim_{clipIndex}";
    }
}
