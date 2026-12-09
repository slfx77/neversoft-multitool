// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One point of a Doctor Octopus tentacle ribbon: a joint that turns about its axis to face the camera.</summary>
/// <param name="BoneIndex">The joint's bone in the character skeleton.</param>
/// <param name="Axis">
///     The joint's node-local turning axis, the unit direction from the next point to this one. The joint rests with the
///     document's axes, so this is that direction at rest in document space.
/// </param>
/// <param name="Front">The joint's node-local front, perpendicular to the axis; facing turns it toward the camera.</param>
internal readonly record struct PsxSplineRibbonJoint(int BoneIndex, Vector3 Axis, Vector3 Front);

/// <summary>
///     Marks one of Doctor Octopus's tentacle ribbons, which the game draws flat and turned to the camera every frame
///     (final ribbon class, draw 0x8002F828 with its side vector 0x800601E0). Each ribbon point is a joint; its two
///     vertices sit at minus and plus the half-width along the joint's +X, which faces the camera once the joint turns
///     about its axis toward the camera position (<see cref="PsxSplineAppendageFrames" />).
/// </summary>
/// <param name="Joints">The ribbon's 19 points, shoulder first.</param>
/// <param name="HalfWidth">The half-width, 10 world units (0x8002F7CC sets every point to 10), in document units.</param>
internal sealed record PsxSplineRibbonMetadata(IReadOnlyList<PsxSplineRibbonJoint> Joints, float HalfWidth)
    : NativeRenderMetadata("psx-spline-ribbon")
{
    /// <summary>The evidence for the facing rule, kept with each joint's declaration.</summary>
    internal const string FacingEvidence =
        "Spider-Man PS1 final (SLUS_008.75): ribbon draw 0x8002F828 sets point i's side to normalize(d x (Cam - " +
        "P[i+1])) with d = P[i] - P[i+1] and the camera position at 0x800A575C (side routine 0x800601E0), the last " +
        "point reusing the last segment's side; vertices are P[i] -/+ side * width.";

    /// <summary>The evidence for when the facing is computed, kept with each joint's declaration.</summary>
    internal const string ScheduleEvidence =
        "Spider-Man PS1 final: the ribbon is rebuilt in every draw (0x8002F828, ribbon vtable 0x80093E3C) from the " +
        "samples the AI tick (docock.bin 0x80101E70 -> 0x801026F0) computes from the animated controllers.";
}
