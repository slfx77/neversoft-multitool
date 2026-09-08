using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     A vertex produced by running a DS display list. <see cref="Matrix" /> is the
///     provenance of the matrix that transformed it — the display-list offset of
///     the last matrix command that produced the value (-1 = the initial identity).
///     The DS has no per-vertex bone indices; a vertex belongs to whatever matrix
///     was current when it was drawn, so provenance IS its joint identity, stable
///     across frames because the runtime animates by rewriting matrix operands in
///     place rather than by restructuring the list.
/// </summary>
public readonly record struct NdsVertex(
    Vector3 Position,
    Vector4 Color,
    Vector2 TexCoord,
    int Matrix = -1)
{
    /// <summary>
    ///     Original vertex coordinates before the position matrix. A singular
    ///     matrix cannot be inverted to recover these from <see cref="Position" />.
    ///     Manually supplied vertices default to the same coordinates as Position.
    /// </summary>
    public Vector3 LocalPosition { get; init; } = Position;
}
