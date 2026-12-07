// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Collects, while the writer emits one primitive of a PS1 v4 sprite mesh, what each emitted vertex is expanded
///     from, and attaches the result to the primitive as <see cref="PsxSpriteCornerMetadata" />.
/// </summary>
/// <remarks>
///     The writer emits three vertices for each triangle without sharing any, and drops a degenerate triangle whole.
///     The entries are therefore recorded per triangle, from the number of vertices the triangle added, so they stay
///     in step with the primitive's vertices.
/// </remarks>
internal sealed class PsxSpriteCornerRecorder
{
    /// <summary>The only source revision whose corner expansion is established.</summary>
    private const ushort EstablishedRevision = 4;

    private readonly PsxSpriteVertexResolver _resolver;
    private readonly string? _itemRefusal;
    private readonly List<PsxSpriteCornerSource?> _sources = [];
    private bool _hasCorner;

    private PsxSpriteCornerRecorder(PsxSpriteVertexResolver resolver, string? itemRefusal)
    {
        _resolver = resolver;
        _itemRefusal = itemRefusal;
    }

    /// <summary>Starts a recorder for one primitive of a sprite mesh.</summary>
    /// <param name="file">The file the mesh belongs to.</param>
    /// <param name="objectIndex">The object of that file whose mesh is being emitted.</param>
    /// <param name="resolver">The mesh's sprite resolver, or null when the mesh has no sprite vertices.</param>
    /// <returns>
    ///     A recorder for a mesh with sprite vertices in a v4 file; null otherwise, which leaves v3 and v6 documents
    ///     and ordinary meshes exactly as they were.
    /// </returns>
    internal static PsxSpriteCornerRecorder? TryCreate(PsxMeshFile file, int objectIndex,
        PsxSpriteVertexResolver? resolver)
    {
        return file.Version == EstablishedRevision && resolver is not null
            ? new PsxSpriteCornerRecorder(resolver, PsxSpriteCornerAdmission.ItemReason(file, objectIndex))
            : null;
    }

    /// <summary>Records the three vertices one triangle added, or nothing when the writer dropped the triangle.</summary>
    /// <param name="face">The face the triangle belongs to.</param>
    /// <param name="emittedVertices">How many vertices the triangle added to the primitive: three or none.</param>
    /// <param name="firstSlot">The face slot of the triangle's first vertex.</param>
    /// <param name="secondSlot">The face slot of its second vertex.</param>
    /// <param name="thirdSlot">The face slot of its third vertex.</param>
    /// <exception cref="InvalidOperationException">The triangle added some other number of vertices.</exception>
    internal void RecordTriangle(PsxFace face, int emittedVertices, int firstSlot, int secondSlot, int thirdSlot)
    {
        if (emittedVertices == 0)
        {
            return;
        }

        if (emittedVertices != 3)
        {
            throw new InvalidOperationException("A PS1 triangle adds three vertices to its primitive or none.");
        }

        Record(face, firstSlot);
        Record(face, secondSlot);
        Record(face, thirdSlot);
    }

    /// <summary>Attaches the recorded sources to the primitive the faces were emitted into.</summary>
    /// <param name="primitive">The primitive just added, or null when no triangle was emitted.</param>
    /// <exception cref="InvalidOperationException">The sources do not match the primitive's vertices one to one.</exception>
    /// <remarks>A primitive none of whose vertices is a corner gets no record.</remarks>
    internal void Attach(ModelPrimitive? primitive)
    {
        if (!_hasCorner)
        {
            return;
        }

        if (primitive is null || primitive.Vertices.Length != _sources.Count)
        {
            throw new InvalidOperationException("The sprite corner sources fell out of step with the emitted vertices.");
        }

        primitive.NativeMetadata.Add(new PsxSpriteCornerMetadata(_sources.ToArray(), _itemRefusal));
    }

    /// <summary>Moves every recorded anchor and mate of a mesh, when the writer moves the mesh's positions.</summary>
    /// <param name="mesh">The mesh whose positions were moved.</param>
    /// <param name="offset">The vector added to each position.</param>
    internal static void Translate(ModelMesh mesh, Vector3 offset)
    {
        foreach (var metadata in mesh.Primitives.Select(static primitive => primitive.NativeMetadata))
        {
            for (var index = 0; index < metadata.Count; index++)
            {
                if (metadata[index] is PsxSpriteCornerMetadata corners)
                {
                    metadata[index] = corners with
                    {
                        Corners = corners.Corners.Select(corner => Translate(corner, offset)).ToArray()
                    };
                }
            }
        }
    }

    private static PsxSpriteCornerSource? Translate(PsxSpriteCornerSource? corner, Vector3 offset)
    {
        return corner is { } source
            ? source with { Anchor = source.Anchor + offset, Mate = source.Mate + offset }
            : null;
    }

    private void Record(PsxFace face, int slot)
    {
        if (_resolver.TryResolveCorner(PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot), out var corner))
        {
            _sources.Add(corner);
            _hasCorner = true;
            return;
        }

        _sources.Add(null);
    }
}
