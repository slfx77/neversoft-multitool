// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The joints NMT adds to a spline boss's skeleton for the parts the game builds every frame from the controller
///     boxes: Doctor Octopus's four tentacle ribbons and claws, and Scorpion's tail rings.
/// </summary>
/// <remarks>
///     <para>
///         The joints follow the character's own bones, one per file object, as root bones whose transforms are in
///         skeleton space. Doctor Octopus gets 19 ribbon points per tentacle, tentacle by tentacle, then one claw per
///         tentacle; Scorpion gets his rings 1 to 21. A joint binds at its point with the document's axes, a translation
///         alone, so a clip plays it from an exact rest (<see cref="PsxV6SceneAdapter.TryExactComponents" />); the frame
///         the game gives the point at rest lives in the vertices bound to it, and every clip key turns the joint by its
///         frame at that key against the rest frame (<see cref="PsxSplineAppendagePoses" />).
///     </para>
///     <para>
///         Scorpion's tail is built only on the layout his code hard-codes (final scorpion.bin 0x80125874 and
///         0x80126FD4): controllers 17 to 23, the tail's first ring on part 1 and its last on the hook, part 16, which the
///         chain discovery confirms by animation (<see cref="PsxSplineControllerChain.EmbeddedTipObjectIndex" />). The
///         PC port orders its parts otherwise and its code was not read, so no tail is built there.
///     </para>
/// </remarks>
internal sealed class PsxSplineAppendageRig
{
    /// <summary>Ribbon points per tentacle: the samples of <see cref="PsxSplineBezier.OckSamples" />.</summary>
    internal const int RibbonPoints = 19;

    /// <summary>Doctor Octopus's tentacles.</summary>
    internal const int Tentacles = 4;

    /// <summary>Scorpion's tail rings: ring 0 on the body, rings 1 to 21 on joints, ring 22 on the hook.</summary>
    internal const int TailRings = 23;

    /// <summary>Scorpion's body, which carries the tail's first ring.</summary>
    internal const int BodyPart = 1;

    /// <summary>Scorpion's hook, which carries the tail's last ring.</summary>
    internal const int HookPart = 16;

    /// <summary>Scorpion's first tail controller.</summary>
    private const int FirstTailController = 17;

    /// <summary>Ring 0's centre on part 1 and its four side points, in model units (scorpion.bin data 0x80128C30).</summary>
    private static readonly Vector3[] BodyPoints =
        [new(0, 368, 464), new(0, 368, 704), new(240, 368, 464), new(0, 368, 224), new(-239, 368, 464)];

    /// <summary>Ring 22's centre on part 16 and its four side points, in model units (scorpion.bin data 0x80128C50).</summary>
    private static readonly Vector3[] HookPoints =
        [new(0, -1, 0), new(120, -1, 0), new(0, -1, -120), new(-119, -1, 0), new(0, -1, 120)];

    private readonly string[] _names;
    private readonly Vector3[] _bodyPoints;
    private readonly Vector3[] _hookPoints;

    private PsxSplineAppendageRig(IReadOnlyList<PsxSplineControllerChain> chains, int firstBone, float worldUnit,
        float modelUnit)
    {
        Chains = chains;
        FirstBone = firstBone;
        WorldUnit = worldUnit;
        IsTail = chains.Count == 1;
        BoneCount = IsTail ? TailRings - 2 : Tentacles * (RibbonPoints + 1);
        _names = new string[BoneCount];
        for (var index = 0; index < BoneCount; index++)
        {
            if (IsTail)
            {
                _names[index] = $"tail_ring_{index + 1:D2}";
            }
            else
            {
                _names[index] = index < Tentacles * RibbonPoints
                    ? $"tentacle_{index / RibbonPoints}_point_{index % RibbonPoints:D2}"
                    : $"tentacle_{index - Tentacles * RibbonPoints}_claw";
            }
        }

        _bodyPoints = BodyPoints.Select(point => PsxMeshSemantics.ToGltfPosition(point * modelUnit)).ToArray();
        _hookPoints = HookPoints.Select(point => PsxMeshSemantics.ToGltfPosition(point * modelUnit)).ToArray();
    }

    /// <summary>The controller chains, in the order the game pairs them.</summary>
    internal IReadOnlyList<PsxSplineControllerChain> Chains { get; }

    /// <summary>The skeleton index of the first added joint: the file's object count.</summary>
    internal int FirstBone { get; }

    /// <summary>The number of added joints.</summary>
    internal int BoneCount { get; }

    /// <summary>Whether this is Scorpion's tail rather than Doctor Octopus's tentacles.</summary>
    internal bool IsTail { get; }

    /// <summary>One world unit (object position raw / 4096) in document units.</summary>
    internal float WorldUnit { get; }

    /// <summary>Plans the joints for a figure's discovered chains.</summary>
    /// <param name="file">The parsed character file.</param>
    /// <param name="chains">The discovered controller chains.</param>
    /// <returns>The rig, or null when the figure has no appendage the game builds as read.</returns>
    internal static PsxSplineAppendageRig? TryCreate(PsxMeshFile file, IReadOnlyList<PsxSplineControllerChain> chains)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(chains);
        var worldUnit = file.TranslationDivisor > 0f ? 1f / file.TranslationDivisor : 1f;
        var modelUnit = file.ScaleDivisor > 0f ? 1f / file.ScaleDivisor : 1f;
        if (chains.Count == Tentacles && chains.All(static chain => chain.ObjectIndices.Count == 7))
        {
            return new PsxSplineAppendageRig(chains, file.Objects.Count, worldUnit, modelUnit);
        }

        return chains.Count == 1
               && chains[0].ObjectIndices.SequenceEqual(Enumerable.Range(FirstTailController, 7))
               && chains[0].EmbeddedTipObjectIndex == HookPart
               && file.Objects.Count > FirstTailController + 6
            ? new PsxSplineAppendageRig(chains, file.Objects.Count, worldUnit, modelUnit)
            : null;
    }

    /// <summary>The added joint of one tentacle ribbon point.</summary>
    /// <param name="tentacle">The tentacle, 0 to 3, in the game's order.</param>
    /// <param name="point">The point, 0 at the shoulder to 18 at the claw.</param>
    /// <returns>The bone index in the skeleton.</returns>
    internal int RibbonBone(int tentacle, int point) => FirstBone + tentacle * RibbonPoints + point;

    /// <summary>The added joint of one tentacle's claw.</summary>
    /// <param name="tentacle">The tentacle, 0 to 3.</param>
    /// <returns>The bone index in the skeleton.</returns>
    internal int ClawBone(int tentacle) => FirstBone + Tentacles * RibbonPoints + tentacle;

    /// <summary>The added joint of one of Scorpion's inner tail rings.</summary>
    /// <param name="ring">The ring, 1 to 21.</param>
    /// <returns>The bone index in the skeleton.</returns>
    internal int RingBone(int ring) => FirstBone + ring - 1;

    /// <summary>The name of an added joint, before any instance prefix.</summary>
    /// <param name="index">The joint's index among the added ones.</param>
    /// <returns>The bone name.</returns>
    internal string BoneName(int index) => _names[index];

    /// <summary>Ring 0's centre (index 0) or side point s (index s + 1) on the body part, in its local document units.</summary>
    /// <param name="index">0 for the centre, 1 to 4 for sides 0 to 3.</param>
    /// <returns>The part-local point.</returns>
    internal Vector3 BodyPoint(int index) => _bodyPoints[index];

    /// <summary>Ring 22's centre (index 0) or side point s (index s + 1) on the hook, in its local document units.</summary>
    /// <param name="index">0 for the centre, 1 to 4 for sides 0 to 3.</param>
    /// <returns>The part-local point.</returns>
    internal Vector3 HookPoint(int index) => _hookPoints[index];

    /// <summary>Whether the skeleton carries this rig's joints after the file's own bones.</summary>
    /// <param name="skeleton">The character skeleton.</param>
    /// <returns>True when every added joint is present, in order.</returns>
    internal bool IsBuiltOn(ModelSkeleton skeleton)
    {
        if (skeleton.Bones.Count != FirstBone + BoneCount)
        {
            return false;
        }

        for (var index = 0; index < BoneCount; index++)
        {
            var bone = skeleton.Bones[FirstBone + index];
            if (bone.ParentIndex != -1 || !bone.Name.EndsWith(_names[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Adds the joints at their rest frames.</summary>
    /// <param name="skeleton">The character skeleton, holding exactly the file's own bones.</param>
    /// <param name="rest">The rest frame of every added joint.</param>
    /// <param name="boneNamePrefix">The instance prefix of the skeleton's bone names.</param>
    internal void AddJoints(ModelSkeleton skeleton, IReadOnlyList<PsxSplineAppendageFrames.Frame> rest,
        string boneNamePrefix)
    {
        if (skeleton.Bones.Count != FirstBone || rest.Count != BoneCount)
        {
            throw new InvalidOperationException("The spline appendage joints follow the file's own bones exactly.");
        }

        for (var index = 0; index < BoneCount; index++)
        {
            var position = rest[index].Position;
            skeleton.Bones.Add(new ModelBone
            {
                Name = string.Concat(boneNamePrefix, _names[index]),
                ParentIndex = -1,
                LocalTransform = Matrix4x4.CreateTranslation(position),
                InverseBindMatrix = Matrix4x4.CreateTranslation(-position)
            });
        }
    }
}
