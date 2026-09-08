using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Per-bone rotation and translation keyframe track.</summary>
public sealed class SkaBoneTrack
{
    public required int BoneIndex { get; init; }
    public required SkaRotationKey[] RotationKeys { get; init; }
    public required SkaTranslationKey[] TranslationKeys { get; init; }

    /// <summary>
    ///     Original integer timestamps for the exact Remix CUT compressed/OBA
    ///     profiles. Null means no native-clock provenance; an empty array
    ///     records an authored empty channel. These align with the corresponding
    ///     decoded keys, whose portable seconds and values remain unchanged.
    /// </summary>
    internal int[]? SourceRotationTicks { get; init; }

    internal int[]? SourceTranslationTicks { get; init; }

    /// <summary>
    ///     Original Q header sign bits for the same profiles. The portable
    ///     decoder canonicalizes zero XYZ to identity, so its W cannot recover
    ///     every authored sign (the native high-resolution evaluator does not
    ///     apply that zero shortcut).
    /// </summary>
    internal bool[]? SourceRotationWNegative { get; init; }

    /// <summary>
    ///     Original decoded XYZ before conjugation or zero canonicalization,
    ///     aligned with SourceRotationTicks. In particular, high-resolution OBA
    ///     components smaller than the portable decoder's zero threshold must
    ///     remain available to native evaluation.
    /// </summary>
    internal Vector3[]? SourceRotationComponents { get; init; }

    /// <summary>
    ///     QbKey of the bone/node this track drives, when the file names its
    ///     targets (THAW OBJECTANIMDATA cutscene/camera anims). Null for
    ///     skeleton anims, whose tracks bind by index.
    /// </summary>
    public uint? BoneNameChecksum { get; init; }
}
