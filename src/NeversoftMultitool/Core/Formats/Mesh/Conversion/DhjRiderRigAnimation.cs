// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects a qualified DHJ rider action into editable integer-source-frame STEP channels.</summary>
/// <remarks>
/// Each physical joint has a constant MBAC matrix at node 2*i and a TRS child at node 2*i+1.
/// Only the child is animated here. The caller must retain the original constant matrices, palette order
/// and vertex ownership. These keys describe every integer source frame, not the subset visited by
/// the game. Actual tick histories, inclusive-end completion and loop-reset overshoot remain the
/// responsibility of <see cref="DhjAnimationTimeline" />.
/// </remarks>
internal static class DhjRiderRigAnimation
{
    // Bounds the expanded component buffers to 40 MiB before the immutable track copies.
    private const int MaximumBoneFrames = 1_048_576;
    private const double TrsRoundTripTolerance = 0.000002;

    /// <summary>Converts one source frame to seconds under an explicitly selected fixed simulation step.</summary>
    /// <param name="simulationLoop">Exactly tutorial (40 ms) or race (45 ms), without a wall-clock claim.</param>
    /// <returns>32/80 of the selected simulation tick, in seconds.</returns>
    /// <exception cref="ArgumentNullException">The loop is null.</exception>
    /// <exception cref="ArgumentException">The loop does not name a supported explicit interpretation.</exception>
    internal static double SecondsPerSourceFrame(string simulationLoop)
    {
        ArgumentNullException.ThrowIfNull(simulationLoop);
        var tickSeconds = simulationLoop switch
        {
            "tutorial" => 0.040,
            "race" => 0.045,
            _ => throw new ArgumentException("Select the explicit tutorial or race simulation loop.",
                nameof(simulationLoop))
        };
        return DhjAnimationTimeline.FrameDivisor / 80d * tickSeconds;
    }

    /// <summary>Samples action zero at every integer frame of an inclusive selected range.</summary>
    /// <param name="table">The already parsed and qualified single ordinary MTRA action.</param>
    /// <param name="name">The output clip label, independent of the original action-zero identity.</param>
    /// <param name="simulationLoop">The explicit tutorial or race simulation-step interpretation.</param>
    /// <param name="first">The inclusive first source frame, mapped to clip time zero.</param>
    /// <param name="last">The inclusive last source frame; null selects the authored endpoint.</param>
    /// <param name="token">Cancels validation and sampling before publishing any channels.</param>
    /// <returns>Owned STEP translation, rotation and scale channels targeting node 2*i+1 for every bone.</returns>
    /// <exception cref="ArgumentNullException">The table, name or loop is null.</exception>
    /// <exception cref="ArgumentException">The name is blank or the loop interpretation is unknown.</exception>
    /// <exception cref="InvalidDataException">
    /// The action shape, selected range, expansion bound, pattern history or sampled TRS is unsupported.
    /// </exception>
    /// <exception cref="OperationCanceledException">Sampling was canceled.</exception>
    internal static SceneAnimation Create(MascotCapsuleActionTable table, string name, string simulationLoop,
        int first = 0, int? last = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        token.ThrowIfCancellationRequested();
        var secondsPerFrame = SecondsPerSourceFrame(simulationLoop);
        if (table.Actions is not { Length: 1 } || table.Actions[0] is not { } action ||
            table.BoneCount is < 1 or > 256 || action.Bones is null || action.Bones.Length != table.BoneCount ||
            action.FrameCount is < 1 or > 65535 || action.DynamicPatterns is null)
        {
            throw Invalid("Expected one bounded ordinary action with a complete bone table");
        }

        var end = last ?? action.FrameCount;
        if (first < 0 || end < first || end > action.FrameCount)
        {
            throw Invalid("Select an ordered inclusive range inside action zero");
        }
        var sampleCount = end - first + 1;
        if ((long)sampleCount * table.BoneCount > MaximumBoneFrames)
        {
            throw Invalid("The integer-frame expansion exceeds 1,048,576 bone samples");
        }
        var pattern = ConstantPattern(action, token);
        var types = new JsonArray();
        foreach (var bone in action.Bones)
        {
            token.ThrowIfCancellationRequested();
            if (bone is null || bone.Type > 6)
            {
                throw Invalid("Every source bone must retain a supported original transform type");
            }
            types.Add(JsonValue.Create((int)bone.Type));
        }

        var times = new float[sampleCount];
        var translations = new float[table.BoneCount][];
        var rotations = new float[table.BoneCount][];
        var scales = new float[table.BoneCount][];
        for (var bone = 0; bone < table.BoneCount; bone++)
        {
            token.ThrowIfCancellationRequested();
            translations[bone] = new float[sampleCount * 3];
            rotations[bone] = new float[sampleCount * 4];
            scales[bone] = new float[sampleCount * 3];
        }
        for (var sample = 0; sample < sampleCount; sample++)
        {
            token.ThrowIfCancellationRequested();
            times[sample] = (float)(sample * secondsPerFrame);
            if (!float.IsFinite(times[sample]) || (sample > 0 && times[sample] <= times[sample - 1]))
            {
                throw Invalid("Source-frame times are not finite and strictly increasing");
            }
            // Reuse the source evaluator, including its axis/roll order, constant types and key endpoints.
            var matrices = table.Evaluate(0, first + sample);
            for (var bone = 0; bone < table.BoneCount; bone++)
            {
                token.ThrowIfCancellationRequested();
                var value = RequireTrs(matrices[bone], bone, first + sample);
                Copy(value.Translation, translations[bone], sample * 3);
                var rotationOffset = sample * 4;
                var rotation = value.Rotation;
                if (sample > 0)
                {
                    var previous = new Quaternion(rotations[bone][rotationOffset - 4],
                        rotations[bone][rotationOffset - 3], rotations[bone][rotationOffset - 2],
                        rotations[bone][rotationOffset - 1]);
                    if (Quaternion.Dot(previous, rotation) < 0)
                    {
                        rotation = Quaternion.Negate(rotation);
                    }
                }
                rotations[bone][rotationOffset] = rotation.X;
                rotations[bone][rotationOffset + 1] = rotation.Y;
                rotations[bone][rotationOffset + 2] = rotation.Z;
                rotations[bone][rotationOffset + 3] = rotation.W;
                Copy(value.Scale, scales[bone], sample * 3);
            }
        }

        var tracks = new List<SceneTransformTrack>(table.BoneCount * 3);
        for (var bone = 0; bone < table.BoneCount; bone++)
        {
            token.ThrowIfCancellationRequested();
            var node = bone * 2 + 1;
            // Keep the final endpoint on one deterministic channel even when every joint is constant.
            tracks.Add(CompactTrack(node, SceneTransformProperty.Translation, times, translations[bone], 3,
                retainEndpoint: bone == 0, token));
            tracks.Add(CompactTrack(node, SceneTransformProperty.Rotation, times, rotations[bone], 4,
                retainEndpoint: false, token));
            tracks.Add(CompactTrack(node, SceneTransformProperty.Scale, times, scales[bone], 3,
                retainEndpoint: false, token));
        }

        var metadata = new JsonObject
        {
            ["sourceAction"] = 0,
            ["sourceFrameEndpoint"] = action.FrameCount,
            ["firstSourceFrame"] = first,
            ["lastSourceFrameInclusive"] = end,
            ["sourceTransformTypes"] = types,
            ["constantPatternMask"] = pattern,
            ["simulationLoop"] = simulationLoop,
            ["simulationTickSeconds"] = simulationLoop == "tutorial" ? 0.040 : 0.045,
            ["riderClockUnitsPerTick"] = 80,
            ["sourceFrameDivisor"] = DhjAnimationTimeline.FrameDivisor,
            ["secondsPerSourceFrame"] = secondsPerFrame,
            ["sampling"] = "every-integer-source-frame-step",
            ["compaction"] = "exact-consecutive-component-values-after-quaternion-sign-alignment",
            ["callerTickHistoryApplied"] = false,
            ["loopResetApplied"] = false,
            ["trsRoundTripRelativeTolerance"] = TrsRoundTripTolerance
        };
        return new SceneAnimation(name, [], metadata.ToJsonString(), transformTracks: tracks,
            durationSeconds: times[^1], timing: new SceneAnimationTiming(1d / secondsPerFrame,
                rawRate: 80, rawRateUnit: "rider-clock-units-per-simulation-tick",
                provenance: SceneValueProvenance.ReverseEngineered,
                evidence: "DHJ bf.a/az.b rider clock 80*z.a, ct divisor 32; explicit " + simulationLoop +
                          " fixed-step interpretation. Integer source-frame keys do not reproduce tick skipping, " +
                          "catch-up, pauses or inclusive-end loop resets."));
    }

    private static SceneTransformTrack CompactTrack(int node, SceneTransformProperty property, float[] times,
        float[] values, int components, bool retainEndpoint, CancellationToken token)
    {
        var compactTimes = new List<float>();
        var compactValues = new List<float>();
        for (var sample = 0; sample < times.Length; sample++)
        {
            token.ThrowIfCancellationRequested();
            var changed = sample == 0 || (retainEndpoint && sample == times.Length - 1);
            var offset = sample * components;
            for (var component = 0; !changed && component < components; component++)
            {
                changed = BitConverter.SingleToInt32Bits(values[offset + component]) !=
                          BitConverter.SingleToInt32Bits(values[offset - components + component]);
            }
            if (!changed)
            {
                continue;
            }
            compactTimes.Add(times[sample]);
            for (var component = 0; component < components; component++)
            {
                compactValues.Add(values[offset + component]);
            }
        }
        return new SceneTransformTrack(node, property, compactTimes, compactValues, SceneInterpolation.Step);
    }

    private static uint ConstantPattern(MascotCapsuleActionTable.Action action, CancellationToken token)
    {
        uint mask = 0;
        var previous = -1;
        foreach (var key in action.DynamicPatterns)
        {
            token.ThrowIfCancellationRequested();
            if (key is null || key.Frame <= previous || key.Frame < 0 || key.Frame > action.FrameCount)
            {
                throw Invalid("Pattern keys must be ordered inside the inclusive action range");
            }
            if (key.Frame == 0)
            {
                mask = key.Mask;
            }
            else if (key.Mask != mask)
            {
                throw Invalid("Pattern switches require material or visibility animation and cannot be dropped");
            }
            previous = key.Frame;
        }
        return mask;
    }

    private static SceneTrs RequireTrs(Matrix4x4 matrix, int bone, int frame)
    {
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation) ||
            !float.IsFinite(rotation.LengthSquared()) || MathF.Abs(rotation.LengthSquared() - 1) > 0.0001f)
        {
            throw Invalid($"Bone {bone} frame {frame} cannot be represented by finite TRS components");
        }
        var result = new SceneTrs(translation, rotation, scale);
        var rebuilt = result.ToMatrix();
        // Decompose can return success for a sheared matrix. Require the entire matrix to round-trip,
        // permitting only float decomposition noise, never an unchecked affine approximation.
        ReadOnlySpan<float> original = [matrix.M11, matrix.M12, matrix.M13, matrix.M14,
            matrix.M21, matrix.M22, matrix.M23, matrix.M24, matrix.M31, matrix.M32, matrix.M33, matrix.M34,
            matrix.M41, matrix.M42, matrix.M43, matrix.M44];
        ReadOnlySpan<float> recomposed = [rebuilt.M11, rebuilt.M12, rebuilt.M13, rebuilt.M14,
            rebuilt.M21, rebuilt.M22, rebuilt.M23, rebuilt.M24, rebuilt.M31, rebuilt.M32, rebuilt.M33, rebuilt.M34,
            rebuilt.M41, rebuilt.M42, rebuilt.M43, rebuilt.M44];
        for (var index = 0; index < original.Length; index++)
        {
            if (!float.IsFinite(original[index]) || !float.IsFinite(recomposed[index]) ||
                Math.Abs((double)original[index] - recomposed[index]) >
                TrsRoundTripTolerance * Math.Max(1d, Math.Abs(original[index])))
            {
                throw Invalid($"Bone {bone} frame {frame} has an affine transform outside the TRS round-trip bound");
            }
        }
        return result;
    }

    private static void Copy(Vector3 value, float[] destination, int offset)
    {
        destination[offset] = value.X;
        destination[offset + 1] = value.Y;
        destination[offset + 2] = value.Z;
    }

    private static InvalidDataException Invalid(string message) => new("DHJ rider rig animation: " + message + ".");
}
