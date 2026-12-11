// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

internal sealed record WiiGxIndirectGeometry(WiiGxIndirectMaterialInputs Material, WiiGxIndirectCoordinates[] Corners)
{
    internal static WiiGxIndirectGeometry? Read(MeshPrimitive primitive, int count,
        WiiGxIndirectLighting? lighting, WiiGxIndirectMaterialLoader materials)
    {
        if (lighting is null || primitive.Material is not { } material ||
            primitive.GetVertexAccessor("TEXCOORD_0") is not { Dimensions: DimensionType.VEC2 } uv ||
            primitive.GetVertexAccessor(PsxOverbrightVertexColor1Texture1.AttributeName) is not
                { Dimensions: DimensionType.VEC4 } color || uv.Count != count || color.Count != count ||
            ReadBasis(WiiGxBasisGeometry.NormalName) is not { } normals ||
            ReadBasis(WiiGxBasisGeometry.TangentName) is not { } tangents ||
            ReadBasis(WiiGxBasisGeometry.BinormalName) is not { } binormals ||
            materials.Read(material) is not { } inputs)
        {
            return null;
        }

        var texCoords = uv.AsVector2Array();
        var colors = color.AsVector4Array();
        var corners = new WiiGxIndirectCoordinates[count];
        for (var i = 0; i < count; i++)
        {
            var raw = colors[i];
            if (!(raw.X is >= 0 and < 2f && raw.Y is >= 0 and < 2f && raw.Z is >= 0 and < 2f && raw.W is >= 0 and <= 1f) ||
                !float.IsFinite(texCoords[i].X) || !float.IsFinite(texCoords[i].Y) ||
                !WiiGxBasisGeometry.IsFinite(normals[i]) || !WiiGxBasisGeometry.IsFinite(tangents[i]) ||
                !WiiGxBasisGeometry.IsFinite(binormals[i]))
            {
                return null;
            }
            var basis = new NgcWiiNormalBasis(normals[i], tangents[i], binormals[i]);
            var corner = lighting.Generate(texCoords[i], basis, inputs.BaseDimensions, inputs.AuxiliaryDimensions);
            if (!FitsFixedPoint(corner.Base) || !FitsFixedPoint(corner.Tangent) ||
                !FitsFixedPoint(corner.Binormal) || !FitsFixedPoint(corner.Lookup))
            {
                return null;
            }
            corners[i] = corner;
        }
        return new(inputs, corners);

        IReadOnlyList<Vector3>? ReadBasis(string name) =>
            primitive.GetVertexAccessor(name) is { Dimensions: DimensionType.VEC3 } accessor && accessor.Count == count
                ? accessor.AsVector3Array() : null;
    }

    private static bool FitsFixedPoint(Vector2 value)
    {
        const float limit = (int.MaxValue + 1f) / 128f;
        return MathF.Abs(value.X) < limit && MathF.Abs(value.Y) < limit;
    }
}
