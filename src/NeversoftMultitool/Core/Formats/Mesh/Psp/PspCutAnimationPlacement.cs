using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Bakes the authored actor-world transform into skeletal root zero without
///     changing the rig, inverse binds, weights, or static mesh. Heads follow
///     their parent's animated neck, never the head's independent OBA track.
/// </summary>
/// <remarks>
///     The row-vector runtime composes local * parent and skeleton * actor.
///     GetBonePosition/Matrix apply the runtime's uniform inverse to the skin matrix;
///     dummy_scale_zz changes only the neck's orientation basis when present.
///     See cutscenedetails.cpp update_moving_objects and Skeleton.cpp
///     GetBoneMatrix/GetBonePosition, independently pinned to Remix BOOT.BIN.
///     Portable Q/T normalizes exact quaternion endpoints. The native endpoint
///     copy branch can retain non-unit keys and therefore affine distortion;
///     that fidelity gap is not covered by the NLERP/SLERP bake tolerances.
/// </remarks>
internal static class PspCutAnimationPlacement
{
    internal const uint NeckName = 0x5A0E0860;

    internal const uint DummyScaleName = 0x9F173EEB;

    // glTF LINEAR rotations use SLERP, whereas Remix uses NLERP. Preserve every
    // authored knot and subdivide at quarter/mid/three-quarter probes; the
    // midpoint alone misses the symmetric NLERP/SLERP timing difference.
    internal const float RotationChordTolerance = 0.0001f; // about 0.012 degrees
    internal const float TranslationTolerance = 0.002f; // native world units
    private const int MaximumSubdivisionDepth = 16;
    private const int MaximumKeysPerTrack = 1_000_000;

    internal static SkaAnimation Compose(
        SkaAnimation animation,
        Ps2Skeleton skeleton,
        SkaBoneTrack bodyWorldTrack,
        PspCutAnimationCatalog.Segment segment,
        Ps2Skeleton? parentSkeleton = null,
        SkaAnimation? parentAnimation = null,
        bool retainNativePose = false,
        CancellationToken cancellationToken = default)
    {
        ValidateRig(animation, skeleton);
        var local = PspCutAnimationCatalog.Rebase(animation, segment);
        // Rebase performs the same finite/key validation for OBA as for SKA.
        _ = PspCutAnimationCatalog.Rebase(new SkaAnimation
        {
            Version = 1,
            Flags = 0,
            Duration = segment.EndTime,
            BoneTracks = [bodyWorldTrack]
        }, segment);

        var neckChain = Array.Empty<int>();
        var dummy = -1;
        var neckIndex = -1;
        if (parentSkeleton != null || parentAnimation != null)
        {
            if (parentSkeleton == null || parentAnimation == null)
            {
                throw new InvalidDataException("A PSP head requires its complete parent rig and clip.");
            }

            ValidateRig(parentAnimation, parentSkeleton);
            _ = PspCutAnimationCatalog.Rebase(parentAnimation, segment);
            var neck = Array.FindIndex(parentSkeleton.Bones, bone => bone.NameChecksum == NeckName);
            if (neck < 0)
            {
                throw new InvalidDataException("The authored PSP head parent has no bone_neck.");
            }

            neckIndex = neck;
            var chain = new List<int>();
            for (var bone = neck; bone >= 0; bone = parentSkeleton.Bones[bone].ParentIndex)
            {
                chain.Add(bone);
            }

            neckChain = chain.ToArray();
            dummy = Array.FindIndex(parentSkeleton.Bones, bone => bone.NameChecksum == DummyScaleName);
        }

        Matrix4x4 RootAt(float time)
        {
            var world = LocalMatrix(bodyWorldTrack, time);
            if (parentSkeleton != null && parentAnimation != null)
            {
                var neck = Matrix4x4.Identity;
                foreach (var bone in neckChain)
                {
                    neck *= LocalMatrix(parentAnimation.BoneTracks[bone], time);
                }
                // InvertUniform transposes the basis; it is not a general
                // matrix inverse. Do not algebraically cancel these factors:
                // authored non-unit neutral quaternions can make IBM non-rigid.
                var neckInverse = parentSkeleton.Bones[neckIndex].InverseBindMatrix;
                neck = PspCutSkeletonFile.InvertUniform(neckInverse) * (neckInverse * neck);
                if (dummy >= 0)
                {
                    var position = neck.Translation;
                    neck.Translation = Vector3.Zero;
                    neck = parentSkeleton.Bones[dummy].InverseBindMatrix * neck;
                    neck.Translation = position;
                }

                world = neck * world;
            }

            return LocalMatrix(animation.BoneTracks[0], time) * world;
        }

        var rootInputs = new List<SkaBoneTrack> { animation.BoneTracks[0], bodyWorldTrack };
        if (parentAnimation != null)
        {
            rootInputs.AddRange(neckChain.Select(bone => parentAnimation.BoneTracks[bone]));
        }

        var rootKnots = Knots(rootInputs.SelectMany(KeyTimes), segment);
        var root = Bake(rootKnots, time => Pose.FromMatrix(RootAt(time)), "root", cancellationToken);
        var tracks = local.BoneTracks.ToArray();
        tracks[0] = Track(animation.BoneTracks[0], root, segment.StartTime);

        for (var bone = 1; bone < tracks.Length; bone++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = animation.BoneTracks[bone];
            var knots = Knots(source.RotationKeys.Select(key => key.Time), segment);
            var rotation = Bake(knots, time => new Pose(
                    PspCutAnimationCatalog.SampleRotation(source.RotationKeys, time), Vector3.Zero),
                $"bone {bone}", cancellationToken);
            tracks[bone] = new SkaBoneTrack
            {
                BoneIndex = source.BoneIndex,
                BoneNameChecksum = source.BoneNameChecksum,
                RotationKeys = rotation.Select(key => new SkaRotationKey(
                    key.Time - segment.StartTime, key.Value.Rotation)).ToArray(),
                TranslationKeys = local.BoneTracks[bone].TranslationKeys
            };
        }

        return new SkaAnimation
        {
            Version = animation.Version,
            Flags = animation.Flags,
            Duration = local.Duration,
            BoneTracks = tracks,
            NativePspPose = retainNativePose
                ? PspNativePoseAnimation.Create(animation, skeleton, bodyWorldTrack, segment, parentSkeleton,
                    parentAnimation)
                : null
        };
    }

    private static SkaBoneTrack Track(SkaBoneTrack source, List<Key> keys, float start)
    {
        return new SkaBoneTrack
        {
            BoneIndex = source.BoneIndex,
            BoneNameChecksum = source.BoneNameChecksum,
            RotationKeys = keys.Select(key => new SkaRotationKey(key.Time - start, key.Value.Rotation)).ToArray(),
            TranslationKeys = keys.Select(key => new SkaTranslationKey(key.Time - start, key.Value.Translation))
                .ToArray()
        };
    }

    private static IEnumerable<float> KeyTimes(SkaBoneTrack track)
    {
        return track.RotationKeys.Select(key => key.Time).Concat(track.TranslationKeys.Select(key => key.Time));
    }

    private static float[] Knots(IEnumerable<float> times, PspCutAnimationCatalog.Segment segment)
    {
        return times.Where(time => time > segment.StartTime && time < segment.EndTime)
            .Prepend(segment.StartTime).Append(segment.EndTime).Distinct().Order().ToArray();
    }

    internal static Matrix4x4 LocalMatrix(SkaBoneTrack track, float time)
    {
        return Matrix4x4.CreateFromQuaternion(PspCutAnimationCatalog.SampleRotation(track.RotationKeys, time))
               * Matrix4x4.CreateTranslation(PspCutAnimationCatalog.SampleTranslation(track.TranslationKeys, time));
    }

    private static void ValidateRig(SkaAnimation animation, Ps2Skeleton skeleton)
    {
        if (animation.CustomKeys.Length != 0 || animation.IsAdditiveTranslation
                                             || animation.BoneTracks.Length == 0 ||
                                             animation.BoneTracks.Length != skeleton.Bones.Length)
        {
            throw new InvalidDataException("PSP placement requires complete absolute skeletal tracks.");
        }

        var names = new HashSet<uint>();
        for (var index = 0; index < skeleton.Bones.Length; index++)
        {
            var bone = skeleton.Bones[index];
            if (!names.Add(bone.NameChecksum) || bone.NameChecksum == 0
                                              || animation.BoneTracks[index].BoneIndex != index
                                              || (index == 0
                                                  ? bone.ParentIndex != -1
                                                  : bone.ParentIndex < 0 || bone.ParentIndex >= index))
            {
                throw new InvalidDataException("PSP placement requires one ordered root-zero hierarchy.");
            }

            var inverse = bone.InverseBindMatrix;
            if (!Matrix4x4.Invert(inverse, out var neutral)
                || !IsFinite(inverse) || !IsFinite(neutral)
                || Math.Abs(inverse.M14) > 1e-6f || Math.Abs(inverse.M24) > 1e-6f
                || Math.Abs(inverse.M34) > 1e-6f || Math.Abs(inverse.M44 - 1) > 1e-6f)
            {
                throw new InvalidDataException($"PSP bone {index} requires a finite invertible affine inverse bind "
                                               + $"(last column {inverse.M14}, {inverse.M24}, {inverse.M34}, {inverse.M44}).");
            }
            // A valid inverse bind need not be rigid: authored non-unit neutral
            // quaternions can encode a non-rigid bind. Keep it unchanged; only
            // the animated actor transform being baked into Q/T must be rigid.
        }
    }

    private static List<Key> Bake(float[] knots, Func<float, Pose> sample, string label,
        CancellationToken cancellationToken = default)
    {
        var result = new List<Key> { new(knots[0], sample(knots[0])) };
        for (var index = 1; index < knots.Length; index++)
        {
            Subdivide(result[^1], new Key(knots[index], sample(knots[index])), 0);
        }

        return result;

        void Subdivide(Key left, Key right, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var subdivide = false;
            var maxRotationError = 0f;
            var maxTranslationError = 0f;
            var middleTime = left.Time + (right.Time - left.Time) * 0.5f;
            var middle = new Key(middleTime, sample(middleTime));
            for (var probe = 1; probe <= 3; probe++)
            {
                var fraction = probe * 0.25f;
                var time = left.Time + (right.Time - left.Time) * fraction;
                var actual = fraction.Equals(0.5f) ? middle.Value : sample(time);
                // At large global times a float quarter-step can round onto an
                // endpoint. Compare the actual representable time, not the
                // ideal fraction that was lost during that rounding.
                var effectiveFraction = (time - left.Time) / (right.Time - left.Time);
                var expected = new Pose(Quaternion.Slerp(left.Value.Rotation, right.Value.Rotation, effectiveFraction),
                    Vector3.Lerp(left.Value.Translation, right.Value.Translation, effectiveFraction));
                maxRotationError = Math.Max(maxRotationError, QuaternionError(actual.Rotation, expected.Rotation));
                maxTranslationError = Math.Max(maxTranslationError,
                    Vector3.Distance(actual.Translation, expected.Translation));
                if (!WithinTolerance(actual, expected))
                {
                    subdivide = true;
                }
            }

            if (subdivide)
            {
                if (depth >= MaximumSubdivisionDepth || middle.Time <= left.Time || middle.Time >= right.Time)
                {
                    throw new InvalidDataException($"PSP {label} cannot meet portable interpolation tolerance "
                                                   + $"at {left.Time:R}..{right.Time:R}, depth {depth}: "
                                                   + $"Q chord {maxRotationError:R}, T {maxTranslationError:R}.");
                }

                Subdivide(left, middle, depth + 1);
                Subdivide(middle, right, depth + 1);
            }
            else
            {
                if (result.Count >= MaximumKeysPerTrack)
                {
                    throw new InvalidDataException("PSP motion exceeds the bounded portable key allocation.");
                }

                result.Add(right);
            }
        }
    }

    private static bool WithinTolerance(Pose actual, Pose expected)
    {
        return QuaternionError(actual.Rotation, expected.Rotation) <= RotationChordTolerance
               && Vector3.DistanceSquared(actual.Translation, expected.Translation)
               <= TranslationTolerance * TranslationTolerance;
    }

    private static float QuaternionError(Quaternion actual, Quaternion expected)
    {
        return (actual - (Quaternion.Dot(actual, expected) < 0 ? Quaternion.Negate(expected) : expected)).Length();
    }

    private static bool IsFinite(Matrix4x4 m)
    {
        return float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14)
               && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24)
               && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34)
               && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
    }

    private readonly record struct Key(float Time, Pose Value);

    private readonly record struct Pose(Quaternion Rotation, Vector3 Translation)
    {
        internal static Pose FromMatrix(Matrix4x4 matrix)
        {
            if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation)
                || !float.IsFinite(rotation.LengthSquared()) || !float.IsFinite(translation.LengthSquared())
                || Vector3.DistanceSquared(scale, Vector3.One) > 0.000001f)
            {
                throw new InvalidDataException("PSP actor placement must remain a finite rigid transform.");
            }

            return new Pose(Quaternion.Normalize(rotation), translation);
        }
    }
}
