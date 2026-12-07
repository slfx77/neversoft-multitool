// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The sprite corners of a mesh in the one arrangement whose expansion is established: type 0 positions followed
///     by a run of type 0x10 corners to the end of the mesh, each corner naming two of those positions.
/// </summary>
/// <remarks>
///     <para>
///         BlockVertices projects the vertices in turn and, at the first one with type bit 0x10, jumps to the sprite
///         handler, which expands that vertex and every later one of the mesh as a corner without testing its type
///         (Spider-Man final: branch 0x8007C37C, handler 0x8007C090). A corner's raw X and raw Y, read as unsigned
///         16-bit values, are byte offsets into the mesh's projected array, eight bytes per vertex, of its anchor and
///         its mate. Its raw Z is the signed half-width.
///     </para>
///     <para>
///         <see cref="TryRead" /> is stricter than the game. It admits a mesh only when every vertex type is 0 or
///         exactly 0x10 and the corners form a suffix, when every offset is a multiple of 8 and names a vertex before
///         the first corner (one already projected), and when each corner's anchor and mate are different vertices
///         at different stored positions. The game would expand any vertex after the first 0x10 one, read whatever an
///         offset names, and divide by zero when anchor and mate project to the same pixel; none of that is
///         established, and no shipped mesh does it.
///     </para>
/// </remarks>
internal sealed class PsxSpriteCornerLayout
{
    /// <summary>The bytes of one vertex in the projected array, the unit of a corner's offsets.</summary>
    private const int ProjectedVertexBytes = 8;

    private readonly PsxSpriteCorner[] _corners;

    private PsxSpriteCornerLayout(int firstCornerIndex, PsxSpriteCorner[] corners)
    {
        FirstCornerIndex = firstCornerIndex;
        _corners = corners;
    }

    /// <summary>The index of the first corner; every vertex from it to the end of the mesh is a corner.</summary>
    internal int FirstCornerIndex { get; }

    /// <summary>The corners in vertex order, the first at <see cref="FirstCornerIndex" />.</summary>
    internal IReadOnlyList<PsxSpriteCorner> Corners => _corners;

    /// <summary>Reads the corner layout of a mesh.</summary>
    /// <param name="mesh">The mesh, with its vertices as the file stores them.</param>
    /// <param name="layout">The layout when the mesh has one.</param>
    /// <param name="reason">Why the mesh has no admitted layout, naming the vertex; empty when it has one.</param>
    /// <returns>Whether the mesh's corners form the established arrangement.</returns>
    internal static bool TryRead(PsxMesh mesh, [NotNullWhen(true)] out PsxSpriteCornerLayout? layout,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        layout = null;
        var vertices = mesh.Vertices;
        if (!TryFindFirstCorner(vertices, out var first, out reason))
        {
            return false;
        }

        var corners = new PsxSpriteCorner[vertices.Count - first];
        for (var index = first; index < vertices.Count; index++)
        {
            if (!TryReadCorner(vertices, first, index, out var corner, out reason))
            {
                return false;
            }

            corners[index - first] = corner;
        }

        layout = new PsxSpriteCornerLayout(first, corners);
        reason = string.Empty;
        return true;
    }

    /// <summary>Finds the corner a vertex is.</summary>
    /// <param name="vertexIndex">The vertex's index in the mesh.</param>
    /// <param name="corner">The corner when the vertex is one.</param>
    /// <returns>Whether the vertex is a corner of this layout.</returns>
    internal bool TryGetCorner(uint vertexIndex, out PsxSpriteCorner corner)
    {
        if (vertexIndex < FirstCornerIndex || vertexIndex - (uint)FirstCornerIndex >= (uint)_corners.Length)
        {
            corner = default;
            return false;
        }

        corner = _corners[vertexIndex - (uint)FirstCornerIndex];
        return true;
    }

    /// <summary>Checks the vertex types and finds where the run of corners starts.</summary>
    private static bool TryFindFirstCorner(List<PsxVertex> vertices, out int first, out string reason)
    {
        first = -1;
        for (var index = 0; index < vertices.Count; index++)
        {
            var type = vertices[index].Type;
            if (type == PsxMeshSemantics.SpriteVertexTypeBit)
            {
                first = first < 0 ? index : first;
                continue;
            }

            if (type != 0)
            {
                reason = $"Vertex {index} has type 0x{type:X4}; a sprite mesh holds only type 0 positions and " +
                         "type 0x0010 corners.";
                return false;
            }

            if (first >= 0)
            {
                reason = $"Vertex {index} is a type 0 position after the first sprite corner, vertex {first}; the " +
                         "game expands every vertex from the first corner on.";
                return false;
            }
        }

        reason = first < 0 ? "The mesh has no sprite corners." : string.Empty;
        return first >= 0;
    }

    /// <summary>Reads one corner and checks that its anchor and mate are distinct positions before the run.</summary>
    private static bool TryReadCorner(List<PsxVertex> vertices, int first, int index, out PsxSpriteCorner corner,
        out string reason)
    {
        corner = default;
        var vertex = vertices[index];
        var anchorOffset = (ushort)vertex.RawX;
        var mateOffset = (ushort)vertex.RawY;
        if (anchorOffset % ProjectedVertexBytes != 0 || mateOffset % ProjectedVertexBytes != 0)
        {
            reason = $"Sprite corner {index} names anchor offset {anchorOffset} and mate offset {mateOffset}; both " +
                     $"must be multiples of {ProjectedVertexBytes}, the size of a projected vertex.";
            return false;
        }

        var anchor = anchorOffset / ProjectedVertexBytes;
        var mate = mateOffset / ProjectedVertexBytes;
        if (anchor >= first || mate >= first)
        {
            reason = $"Sprite corner {index} names anchor {anchor} and mate {mate}; both must be positions before " +
                     $"the first corner, vertex {first}.";
            return false;
        }

        if (anchor == mate)
        {
            reason = $"Sprite corner {index} names vertex {anchor} as both anchor and mate, so it has no axis.";
            return false;
        }

        var anchorVertex = vertices[anchor];
        var mateVertex = vertices[mate];
        if (anchorVertex.RawX == mateVertex.RawX && anchorVertex.RawY == mateVertex.RawY &&
            anchorVertex.RawZ == mateVertex.RawZ)
        {
            reason = $"Sprite corner {index} has its anchor {anchor} and mate {mate} at the same stored position; " +
                     "the game's result for an axis of zero length is not established.";
            return false;
        }

        corner = new PsxSpriteCorner(index, anchor, mate, vertex.RawZ);
        reason = string.Empty;
        return true;
    }
}
