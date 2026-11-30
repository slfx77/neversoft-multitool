using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds an animated, skinned DS model the way the hardware animates it: each
///     frame is produced by scattering the clip's pose into a copy of the display
///     list (<see cref="NdsPoseScatter" />) and re-running the interpreter, and each
///     "bone" is one of the matrices the list transformed vertices with, identified
///     by provenance. The engine has no runtime skeleton — the hierarchy lives in
///     the list's PUSH/MULT/POP nesting — so the bones here are flat, carrying their
///     measured GLOBAL transform per frame. Portable TRS channels can still lose
///     non-TRS affine detail; quaternion normalization is not a fidelity proof.
///     Fail-closed: a clip that cannot be applied (channel counts disagreeing with
///     the geometry's flag census), fails to decompose, or changes the set of
///     vertex-transforming matrices is skipped whole. If no clip survives, the
///     caller keeps the plain static document — an invalid selection never alters
///     the geometry that would have been exported without it.
///     The 30 fps cadence is an explicit export policy, not a measured runtime
///     property of the DS engine.
/// </summary>
internal static class NdsAnimatedModelWriter
{
    public const float FramesPerSecond = 30f;

    /// <summary>
    ///     Rotates Z-up native space into glTF's Y-up, matching the vertex
    ///     conversion in <see cref="NdsGeometryWriter" />: (x, y, z) -> (x, z, -y).
    /// </summary>
    private static readonly Matrix4x4 Basis = new(
        1, 0, 0, 0,
        0, 0, -1, 0,
        0, 1, 0, 0,
        0, 0, 0, 1);

    private static readonly Matrix4x4 BasisInverse = Matrix4x4.Transpose(Basis);

    /// <summary>
    ///     Populates geometry, skeleton, skin and animations. Returns the number of
    ///     clips exported; zero means nothing was applicable and NOTHING was added —
    ///     the caller should populate the static document instead.
    /// </summary>
    public static int TryPopulate(
        ModelDocument document,
        ReadOnlySpan<byte> data,
        NdsGeometryFile file,
        IReadOnlyList<(string Name, NdsAnimationFile Clip)> clips,
        NdsTextureSource? textures, string partPrefix = "", CancellationToken token = default, int? sampleCount = null)
    {
        var applicable = clips.Where(c => NdsPoseScatter.CanApply(file, c.Clip)).ToList();
        if (applicable.Count == 0)
        {
            return 0;
        }

        var bind = document.NativeSource is NdsSkaterNativeSource
            ? NdsGxInterpreter.RunBindWithNormals(data, file)
            : NdsGxInterpreter.RunInterpreter(data, file);
        if (bind.UsedMatrices.Count == 0)
        {
            return 0;
        }

        // Bones in deterministic order; provenance -1 (the initial identity) too,
        // so unposed vertices still bind to a real joint.
        var provenances = bind.UsedMatrices.Keys.Order().ToArray();
        var boneOf = new Dictionary<int, int>(provenances.Length);
        for (var i = 0; i < provenances.Length; i++)
        {
            boneOf[provenances[i]] = i;
        }

        // Ordinary models keep their existing posed vertices and inverse binds.
        // If any bind is singular, retain every vertex in its original joint
        // frame instead; identity inverse binds then apply the authored matrices
        // directly, including their zero scales, without ever inverting them.
        var useLocalPositions = provenances.Any(p =>
            !TryInvertBind(Convert(bind.UsedMatrices[p]), out _));
        var skeleton = new ModelSkeleton
        {
            Name = partPrefix + "skeleton",
            BindMode = useLocalPositions
                ? ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind
                : ModelSkeletonBindMode.Standard
        };
        foreach (var provenance in provenances)
        {
            var global = Convert(bind.UsedMatrices[provenance]);
            var inverse = Matrix4x4.Identity;
            if (useLocalPositions)
            {
                if (!ModelTransformDecomposition.TryDecomposeFiniteAffine(global, out _, out _, out _))
                {
                    return 0;
                }
            }
            else if (!TryInvertBind(global, out inverse))
            {
                return 0;
            }

            skeleton.Bones.Add(new ModelBone
            {
                Name = $"{partPrefix}joint_{skeleton.Bones.Count:D3}",
                LocalTransform = global,
                InverseBindMatrix = inverse
            });
        }

        var skeletonIndex = document.Skeletons.Count;
        var animations = new List<ModelAnimation>();
        var drawableTriangles = useLocalPositions ? CreateTriangleSelection(bind.Groups) : null;
        if (drawableTriangles != null)
        {
            IncludeDrawableTriangles(drawableTriangles, bind.Groups);
        }

        foreach (var (name, clip) in applicable)
        {
            var clipTriangles = useLocalPositions ? CreateTriangleSelection(bind.Groups) : null;
            var animation = BakeClip(name, data, file, clip, provenances, skeletonIndex,
                useLocalPositions ? bind : null, clipTriangles, token, sampleCount ?? clip.Frames,
                document.NativeSource is NdsSkaterNativeSource);
            if (animation != null)
            {
                animations.Add(animation);
                if (drawableTriangles != null && clipTriangles != null)
                {
                    for (var g = 0; g < drawableTriangles.Length; g++)
                    {
                        for (var t = 0; t < drawableTriangles[g].Length; t++)
                        {
                            drawableTriangles[g][t] |= clipTriangles[g][t];
                        }
                    }
                }
            }
        }

        if (animations.Count == 0)
        {
            return 0;
        }

        document.Skeletons.Add(skeleton);
        NdsGeometryWriter.PopulateNdsGeometry(document, file, bind.Groups, textures,
            new NdsSkinAssignment
            {
                SkeletonIndex = skeletonIndex,
                BoneByProvenance = boneOf,
                UseLocalPositions = useLocalPositions,
                DrawableTrianglesByGroup = drawableTriangles == null
                    ? null
                    : bind.Groups.Select((group, i) => (group, selection: drawableTriangles[i]))
                        .ToDictionary(pair => pair.group, pair => pair.selection)
            }, partPrefix, partPrefix);
        document.Animations.AddRange(animations);
        return animations.Count;
    }

    /// <summary>
    ///     Samples every frame of one clip by patch-and-re-run, capturing each
    ///     bone's measured global transform. Null when any frame fails.
    /// </summary>
    private static ModelAnimation? BakeClip(
        string name, ReadOnlySpan<byte> data, NdsGeometryFile file,
        NdsAnimationFile clip, int[] provenances, int skeletonIndex,
        NdsGxInterpreter? localBind, bool[][]? drawableTriangles, CancellationToken token, int frames, bool retainSelection)
    {
        var times = new float[frames];
        var original = retainSelection ? provenances.Select(_ => new Matrix4x4[frames]).ToArray() : null;
        var translations = new float[provenances.Length][];
        var rotations = new float[provenances.Length][];
        var scales = new float[provenances.Length][];
        for (var b = 0; b < provenances.Length; b++)
        {
            translations[b] = new float[frames * 3];
            rotations[b] = new float[frames * 4];
            scales[b] = new float[frames * 3];
        }

        var previous = new Quaternion[provenances.Length];
        for (var f = 0; f < frames; f++)
        {
            token.ThrowIfCancellationRequested();
            times[f] = f / FramesPerSecond;
            var patched = NdsPoseScatter.Apply(data, file, clip, f);
            var posed = NdsGxInterpreter.RunInterpreter(patched, file);
            if (posed.UsedMatrices.Count != provenances.Length ||
                (localBind != null && !HasSameLocalGeometry(localBind.Groups, posed.Groups)))
            {
                return null;
            }

            if (drawableTriangles != null)
            {
                IncludeDrawableTriangles(drawableTriangles, posed.Groups);
            }

            for (var b = 0; b < provenances.Length; b++)
            {
                if (!posed.UsedMatrices.TryGetValue(provenances[b], out var native))
                {
                    return null;
                }

                var global = Convert(native);
                if (original is not null) original[b][f] = global;
                var decomposed = localBind != null
                    ? ModelTransformDecomposition.TryDecomposeFiniteAffine(global, out var s, out var r, out var t)
                    : Matrix4x4.Decompose(global, out s, out r, out t);
                if (!decomposed)
                {
                    return null;
                }

                // Required by glTF. Existing nonsingular TRS export can lose
                // shear here (including the measured PG frontend clock); it needs
                // an affine-preserving representation, not further normalization.
                // The new raw-local route validates recomposition above.
                if (localBind == null)
                {
                    r = Quaternion.Normalize(r);
                }

                // glTF SLERPs the short way; keep successive keys on one hemisphere
                // or an interpolated playhead snaps at sign flips.
                if (f > 0 && Quaternion.Dot(r, previous[b]) < 0)
                {
                    r = new Quaternion(-r.X, -r.Y, -r.Z, -r.W);
                }

                previous[b] = r;

                translations[b][f * 3] = t.X;
                translations[b][f * 3 + 1] = t.Y;
                translations[b][f * 3 + 2] = t.Z;
                rotations[b][f * 4] = r.X;
                rotations[b][f * 4 + 1] = r.Y;
                rotations[b][f * 4 + 2] = r.Z;
                rotations[b][f * 4 + 3] = r.W;
                scales[b][f * 3] = s.X;
                scales[b][f * 3 + 1] = s.Y;
                scales[b][f * 3 + 2] = s.Z;
            }
        }

        var animation = new ModelAnimation { Name = name };
        if (original is not null)
        {
            animation.NdsSelectionSamples.Add(new ModelJointMatrixSamples(skeletonIndex, times, original));
        }
        // The skater selection holds each displayed pose until the next 30 Hz frame.
        var interpolation = retainSelection ? ModelAnimationInterpolation.Step : ModelAnimationInterpolation.Linear;
        for (var b = 0; b < provenances.Length; b++)
        {
            animation.Channels.Add(new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = b,
                Property = ModelAnimationProperty.Translation,
                Interpolation = interpolation,
                Times = times,
                Values = translations[b]
            });
            animation.Channels.Add(new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = b,
                Property = ModelAnimationProperty.Rotation,
                Interpolation = interpolation,
                Times = times,
                Values = rotations[b]
            });
            animation.Channels.Add(new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = b,
                Property = ModelAnimationProperty.Scale,
                Interpolation = interpolation,
                Times = times,
                Values = scales[b]
            });
        }

        return animation;
    }

    private static bool[][] CreateTriangleSelection(IReadOnlyList<NdsGeometryGroup> groups)
    {
        return groups.Select(group => new bool[group.Indices.Count / 3]).ToArray();
    }

    internal static bool TryInvertBind(Matrix4x4 bind, out Matrix4x4 inverse)
    {
        // A mathematically singular matrix assembled with float operations may
        // acquire a tiny nonzero determinant. Invert then returns true but can
        // produce a matrix that does not undo the bind at all. Route those binds
        // through original local coordinates too; never publish that unstable IBM.
        return Matrix4x4.Invert(bind, out inverse)
               && IsNearIdentity(bind * inverse) && IsNearIdentity(inverse * bind);

        static bool IsNearIdentity(Matrix4x4 product)
        {
            // Translation cancellation is expressed in model units, so an
            // absolute identity tolerance there would reject otherwise usable
            // transforms solely because the model is authored far from origin.
            // Require finite translations, and test the dimensionless linear /
            // homogeneous identity. Spatial round-trip fidelity remains a
            // separate source-vertex check, not an implication of this guard.
            if (!float.IsFinite(product.M41) || !float.IsFinite(product.M42) || !float.IsFinite(product.M43))
            {
                return false;
            }

            ReadOnlySpan<float> errors =
            [
                product.M11 - 1, product.M12, product.M13, product.M14,
                product.M21, product.M22 - 1, product.M23, product.M24,
                product.M31, product.M32, product.M33 - 1, product.M34,
                product.M44 - 1
            ];
            foreach (var error in errors)
            {
                if (!float.IsFinite(error) || MathF.Abs(error) > 1e-4f)
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static void IncludeDrawableTriangles(bool[][] selection, IReadOnlyList<NdsGeometryGroup> groups)
    {
        for (var g = 0; g < groups.Count; g++)
        {
            var group = groups[g];
            for (var t = 0; t < selection[g].Length; t++)
            {
                if (selection[g][t])
                {
                    continue;
                }

                var at = t * 3;
                selection[g][t] = NdsGeometryWriter.IsDrawableTriangle(
                    group.Vertices[group.Indices[at]], group.Vertices[group.Indices[at + 1]],
                    group.Vertices[group.Indices[at + 2]]);
            }
        }
    }

    private static bool HasSameLocalGeometry(
        IReadOnlyList<NdsGeometryGroup> bind, IReadOnlyList<NdsGeometryGroup> posed)
    {
        if (bind.Count != posed.Count)
        {
            return false;
        }

        for (var g = 0; g < bind.Count; g++)
        {
            var a = bind[g];
            var b = posed[g];
            if (a.Material != b.Material || a.Vertices.Count != b.Vertices.Count ||
                !a.Indices.SequenceEqual(b.Indices))
            {
                return false;
            }

            for (var v = 0; v < a.Vertices.Count; v++)
            {
                var av = a.Vertices[v];
                var bv = b.Vertices[v];
                if (av.LocalPosition != bv.LocalPosition || av.Matrix != bv.Matrix ||
                    av.Color != bv.Color || av.TexCoord != bv.TexCoord)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Conjugates a native (Z-up) transform into glTF's Y-up space.</summary>
    internal static Matrix4x4 Convert(Matrix4x4 native)
    {
        return BasisInverse * native * Basis;
    }
}
