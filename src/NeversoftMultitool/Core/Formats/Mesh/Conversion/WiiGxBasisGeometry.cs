// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original GX local-space vectors in emitted corner order, before normalization.</summary>
internal sealed record WiiGxBasisGeometry(NgcWiiNormalBasis[] Corners)
{
    internal const string NormalName = "_WII_GX_NORMAL";
    internal const string TangentName = "_WII_GX_TANGENT";
    internal const string BinormalName = "_WII_GX_BINORMAL";

    internal static bool HasCompleteBasis(XbxMesh mesh)
    {
        if (mesh.WiiNormalBasis is not { Length: > 0 } basis || basis.Length != mesh.Vertices.Length)
        {
            return false;
        }
        for (var i = 0; i < basis.Length; i++)
        {
            ref readonly var vertex = ref mesh.Vertices[i];
            if (basis[i] is not { } value || !vertex.HasNormal || !vertex.HasColor ||
                value.Normal != vertex.Normal || !IsFinite(value.Normal) || !IsFinite(value.Tangent) ||
                !IsFinite(value.Binormal) || !float.IsFinite(vertex.TexCoord.X) || !float.IsFinite(vertex.TexCoord.Y))
            {
                return false;
            }
        }
        return true;
    }

    internal static WiiGxBasisGeometry FromCorners(XbxMesh mesh, IReadOnlyList<int> corners)
    {
        var result = new NgcWiiNormalBasis[corners.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = mesh.WiiNormalBasis![corners[i]]!.Value;
        }
        return new WiiGxBasisGeometry(result);
    }

    internal void Validate(ModelPrimitive primitive)
    {
        if (Corners.Length != primitive.Vertices.Length || primitive.WiiFourLayerUvs is not null ||
            primitive.Skin is not null || primitive.MorphTargets is { Count: > 0 })
        {
            throw new InvalidDataException($"Wii primitive '{primitive.Name}' has an unsupported normal basis layout.");
        }
    }

    internal static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
