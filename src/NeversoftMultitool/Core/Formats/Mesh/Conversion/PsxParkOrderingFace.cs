// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original ordering-table inputs in the rebased terrain node's coordinate system.</summary>
internal sealed record PsxParkOrderingFace(float[] Corners, int Bias, int ObjectIndex, int FaceIndex)
    : NativeRenderMetadata("psx_park_ordering_face")
{
    // Invisible and rejected packets still consume an ordinal on disc.
    internal static int[]? GetRawFaceIndices(PsxMesh mesh) =>
        mesh.FaceReadInfos.Count > mesh.Faces.Count
            ? mesh.FaceReadInfos.Where(info => info.IsAccepted).Select(info => info.RawFaceIndex).ToArray()
            : null;

    internal static PsxParkOrderingFace? FromSource(PsxMesh mesh, PsxFace face, Vector3 centroid,
        int bias, int objectIndex, int faceIndex)
    {
        var count = face.IsQuad ? 4 : 3;
        var corners = new float[count * 3];
        for (var slot = 0; slot < count; slot++)
        {
            var index = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
            if (index >= mesh.Vertices.Count) return null;
            var vertex = mesh.Vertices[(int)index];
            var local = PsxMeshSemantics.ToGltfPosition(new Vector3(vertex.X, vertex.Y, vertex.Z)) - centroid;
            corners[slot * 3] = local.X;
            corners[slot * 3 + 1] = local.Y;
            corners[slot * 3 + 2] = local.Z;
        }
        return new(corners, bias, objectIndex, faceIndex);
    }
}
