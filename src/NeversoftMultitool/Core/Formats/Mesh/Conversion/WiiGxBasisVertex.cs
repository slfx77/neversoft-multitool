// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Weld identity includes the original GX basis, raw raster color and each supplied UV.</summary>
internal record struct WiiGxBasisVertex<TPortable> : IVertexCustom where TPortable : struct, IVertexMaterial
{
    private const string RawColor = PsxOverbrightVertexColor1Texture1.AttributeName;
    private static readonly string[] Names =
        [RawColor, WiiGxBasisGeometry.NormalName, WiiGxBasisGeometry.TangentName, WiiGxBasisGeometry.BinormalName];
    private static readonly KeyValuePair<string, AttributeFormat>[] Attributes = EncodingAttributes();
    private TPortable _portable;
    private Vector4 _raw;
    private NgcWiiNormalBasis _basis;

    internal WiiGxBasisVertex(ModelPrimitive primitive, int index)
    {
        _portable = default;
        var vertex = primitive.Vertices[index];
        _raw = vertex.Color;
        _basis = primitive.WiiGxBasis!.Corners[index];
        _portable.SetColor(0, Vector4.Clamp(_raw, Vector4.Zero, Vector4.One));
        _portable.SetTexCoord(0, vertex.TexCoord);
        if (_portable.MaxTextCoords > 1)
        {
            _portable.SetTexCoord(1, primitive.SecondaryTexCoords![index]);
        }
    }

    private static KeyValuePair<string, AttributeFormat>[] EncodingAttributes()
    {
        List<KeyValuePair<string, AttributeFormat>> fields =
        [
            new("COLOR_0", new AttributeFormat(DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, true)),
            new(RawColor, new AttributeFormat(DimensionType.VEC4)),
            new(WiiGxBasisGeometry.NormalName, new AttributeFormat(DimensionType.VEC3)),
            new(WiiGxBasisGeometry.TangentName, new AttributeFormat(DimensionType.VEC3)),
            new(WiiGxBasisGeometry.BinormalName, new AttributeFormat(DimensionType.VEC3)),
            new("TEXCOORD_0", new AttributeFormat(DimensionType.VEC2))
        ];
        if (default(TPortable).MaxTextCoords > 1)
        {
            fields.Add(new("TEXCOORD_1", new AttributeFormat(DimensionType.VEC2)));
        }
        return fields.ToArray();
    }

    public readonly int MaxColors => _portable.MaxColors;
    public readonly int MaxTextCoords => _portable.MaxTextCoords;
    public readonly IEnumerable<string> CustomAttributes => Names;
    readonly IEnumerable<KeyValuePair<string, AttributeFormat>> IVertexReflection.GetEncodingAttributes() => Attributes;
    public readonly Vector4 GetColor(int index) => _portable.GetColor(index);
    public readonly Vector2 GetTexCoord(int index) => _portable.GetTexCoord(index);
    public void SetColor(int setIndex, Vector4 color) => _portable.SetColor(setIndex, Vector4.Clamp(color, Vector4.Zero, Vector4.One));
    public void SetTexCoord(int setIndex, Vector2 coord) => _portable.SetTexCoord(setIndex, coord);

    public readonly bool TryGetCustomAttribute(string attributeName, out object? value)
    {
        value = attributeName switch
        {
            RawColor => _raw,
            WiiGxBasisGeometry.NormalName => _basis.Normal,
            WiiGxBasisGeometry.TangentName => _basis.Tangent,
            WiiGxBasisGeometry.BinormalName => _basis.Binormal,
            _ => null
        };
        return value is not null;
    }

    public void SetCustomAttribute(string attributeName, object value)
    {
        switch (attributeName, value)
        {
            case (RawColor, Vector4 color): _raw = color; break;
            case (WiiGxBasisGeometry.NormalName, Vector3 n): _basis = _basis with { Normal = n }; break;
            case (WiiGxBasisGeometry.TangentName, Vector3 t): _basis = _basis with { Tangent = t }; break;
            case (WiiGxBasisGeometry.BinormalName, Vector3 b): _basis = _basis with { Binormal = b }; break;
        }
    }

    public readonly void Validate()
    {
        if (!WiiGxBasisGeometry.IsFinite(_basis.Normal) || !WiiGxBasisGeometry.IsFinite(_basis.Tangent) ||
            !WiiGxBasisGeometry.IsFinite(_basis.Binormal) || !float.IsFinite(_raw.X) || !float.IsFinite(_raw.Y) ||
            !float.IsFinite(_raw.Z) || !float.IsFinite(_raw.W))
        {
            throw new InvalidDataException("The Wii vertex has an invalid GX basis or raster color.");
        }
    }

    public readonly VertexMaterialDelta Subtract(IVertexMaterial baseValue) => _portable.Subtract(baseValue);

#pragma warning disable RCS1242 // Implements SharpGLTF's IVertexMaterial contract.
    public void Add(in VertexMaterialDelta delta) => _portable.Add(delta);
#pragma warning restore RCS1242
}
