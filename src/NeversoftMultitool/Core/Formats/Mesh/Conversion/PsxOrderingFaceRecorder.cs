// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Collects, while the writer emits the primitives of one PS1 mesh placement, the ordering-table inputs of every
///     face (<see cref="PsxOrderingFaces" />) and records them in the document's <see cref="PsxOrderingFaceTable" />.
/// </summary>
/// <remarks>
///     The writer emits each face as one triangle, or two for a quad, and drops a degenerate triangle whole. A face
///     is recorded with the number of triangles it added, so the entries stay in step with the primitive's triangles;
///     a face that added none is not drawn and not recorded.
/// </remarks>
internal sealed class PsxOrderingFaceRecorder
{
    private const string SpriteDepth = "The depth BlockVertices stores for a sprite corner was not read.";
    private const string MissingVertex = "A face names a vertex its mesh does not have.";

    private readonly PsxOrderingFaceTable _table;
    private readonly PsxOrderingTable _ordering;
    private readonly PsxMesh _mesh;
    private readonly PsxMeshObject? _item;
    private readonly int[]? _rawFaces;
    private readonly bool _sprite;
    private readonly List<int> _triangleFaces = [];
    private readonly List<int> _faceOrdinals = [];
    private readonly List<float> _corners = [];
    private readonly List<PsxFaceBias> _biases = [];
    private bool _missingVertex;

    private PsxOrderingFaceRecorder(PsxOrderingFaceTable table, PsxOrderingTable ordering, PsxMesh mesh,
        PsxMeshObject? item, bool sprite)
    {
        _table = table;
        _ordering = ordering;
        _mesh = mesh;
        _item = item;
        _sprite = sprite;
        _rawFaces = PsxParkOrderingFace.GetRawFaceIndices(mesh);
    }

    /// <summary>Starts a recorder for one placement of a mesh.</summary>
    /// <param name="document">The document the writer emits into.</param>
    /// <param name="profile">The engine facts of the import.</param>
    /// <param name="file">The file the mesh belongs to.</param>
    /// <param name="mesh">The mesh being emitted.</param>
    /// <param name="item">
    ///     The item record the engine reads bias bytes from: the file's own object for the level geometry, a
    ///     zero-filled record for a background layer, or null when the runtime item of the placement was not read.
    /// </param>
    /// <param name="sprite">Whether the mesh has sprite vertices.</param>
    /// <returns>
    ///     A recorder for a PlayStation file in a PS1 document whose build's ordering facts were read; null otherwise,
    ///     which leaves v6 files and documents of an unread build without entries.
    /// </returns>
    internal static PsxOrderingFaceRecorder? TryCreate(ModelDocument document, PsxEngineProfile profile,
        PsxMeshFile file, PsxMesh mesh, PsxMeshObject? item, bool sprite)
    {
        return file.Version != 0x06 && profile.OrderingTable is { } ordering &&
               document.NativeSource is PsxNativeSource source
            ? new PsxOrderingFaceRecorder(source.OrderingFaces, ordering, mesh, item, sprite)
            : null;
    }

    /// <summary>Records one face after the writer emitted it into the current primitive.</summary>
    /// <param name="face">The face.</param>
    /// <param name="faceIndex">Its index among the mesh's accepted faces.</param>
    /// <param name="emittedTriangles">How many triangles it added: none, one, or two for a quad.</param>
    internal void RecordFace(PsxFace face, int faceIndex, int emittedTriangles)
    {
        if (emittedTriangles == 0)
        {
            return;
        }

        var ordinal = _faceOrdinals.Count;
        for (var triangle = 0; triangle < emittedTriangles; triangle++)
        {
            _triangleFaces.Add(ordinal);
        }

        _faceOrdinals.Add(_rawFaces?[faceIndex] ?? faceIndex);
        for (var slot = 0; slot < 4; slot++)
        {
            // The loader copies a triangle's third index into the fourth slot; the disc often stores 0 there.
            var index = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, face.IsQuad ? slot : Math.Min(slot, 2));
            var corner = Vector3.Zero;
            if (index < _mesh.Vertices.Count)
            {
                var vertex = _mesh.Vertices[(int)index];
                corner = PsxMeshSemantics.ToGltfPosition(new Vector3(vertex.X, vertex.Y, vertex.Z));
            }
            else
            {
                _missingVertex = true;
            }

            _corners.Add(corner.X);
            _corners.Add(corner.Y);
            _corners.Add(corner.Z);
        }

        _biases.Add(PsxOrderingBias.ForFace(_ordering, _item, face.Flags));
    }

    /// <summary>Moves the recorded corners of a mesh's primitives, when the writer moves the mesh's positions.</summary>
    /// <param name="mesh">The mesh whose positions were moved.</param>
    /// <param name="offset">The vector added to each position.</param>
    internal void Translate(ModelMesh mesh, Vector3 offset) => _table.Translate(mesh, offset);

    /// <summary>Records the collected faces for the primitive they were emitted into and starts the next.</summary>
    /// <param name="primitive">The primitive just added, or null when no triangle was emitted.</param>
    /// <exception cref="InvalidOperationException">The faces do not cover the primitive's triangles one to one.</exception>
    internal void Attach(ModelPrimitive? primitive)
    {
        try
        {
            if (primitive is null)
            {
                if (_triangleFaces.Count != 0)
                {
                    throw new InvalidOperationException("Ordering faces were recorded for a primitive never emitted.");
                }

                return;
            }

            if (primitive.TriangleCount != _triangleFaces.Count)
            {
                throw new InvalidOperationException("The ordering faces fell out of step with the emitted triangles.");
            }

            _table.Add(_ordering, primitive, new PsxOrderingFaces(_triangleFaces.ToArray(), _faceOrdinals.ToArray(),
                _corners.ToArray(), _biases.ToArray(), _missingVertex ? MissingVertex : _sprite ? SpriteDepth : null));
        }
        finally
        {
            _triangleFaces.Clear();
            _faceOrdinals.Clear();
            _corners.Clear();
            _biases.Clear();
            _missingVertex = false;
        }
    }
}
