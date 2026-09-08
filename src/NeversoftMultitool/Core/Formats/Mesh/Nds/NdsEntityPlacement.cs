using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     One gameplay entity a level places: the model set it draws, where it stands,
///     and the rotation the file states but this codebase does not apply.
/// </summary>
/// <param name="ModelName">The model set's authored name — <c>skate_s</c>, <c>trashcan</c>.</param>
/// <param name="Position">World position, in the same space as the level's geometry.</param>
/// <param name="RotationDegrees">
///     The record's rotation property when it carries one. RECORDED, NOT APPLIED: the
///     values are degrees (100% land in [-180, 360] and almost all are multiples of 5)
///     but which axis they turn about is not established, and a wrong axis would be
///     worse than none.
/// </param>
public sealed record NdsEntityPlacement(
    string ModelName,
    uint SetId,
    Vector3 Position,
    float? RotationDegrees);
