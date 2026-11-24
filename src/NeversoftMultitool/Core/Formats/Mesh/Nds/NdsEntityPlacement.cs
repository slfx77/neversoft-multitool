using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     A gameplay entity's authored model set, position and optional rotation.
/// </summary>
/// <param name="ModelName">The model set's authored name — <c>skate_s</c>, <c>trashcan</c>.</param>
/// <param name="Position">World position, in the same space as the level's geometry.</param>
/// <param name="RotationDegrees">
///     The record's optional rotation in degrees. The Sk8land pickup and NPC
///     constructors apply tag 16 around the source Z axis.
/// </param>
public sealed record NdsEntityPlacement(
    string ModelName,
    uint SetId,
    Vector3 Position,
    float? RotationDegrees)
{
    internal NdsSk8landPlacement? Sk8land { get; init; }
}

/// <summary>Verbatim Sk8land constructor inputs, before conversion to display units.</summary>
internal readonly record struct NdsSk8landPlacement(int Type, int X, int Y, int Z, int Degrees);
