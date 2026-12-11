// SPDX-License-Identifier: 0BSD
using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Rigid Wii vertex key; all four UVs and the original overbright color participate in welding.</summary>
internal record struct WiiFourLayerVertex : IVertexCustom
{
    private const string RawColor = PsxOverbrightVertexColor1Texture1.AttributeName;
    private static readonly string[] CustomNames = [RawColor];
    private static readonly KeyValuePair<string, AttributeFormat>[] Attributes =
    [
        new("COLOR_0", new AttributeFormat(DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, true)),
        new(RawColor, new AttributeFormat(DimensionType.VEC4)),
        new("TEXCOORD_0", new AttributeFormat(DimensionType.VEC2)),
        new("TEXCOORD_1", new AttributeFormat(DimensionType.VEC2)),
        new("TEXCOORD_2", new AttributeFormat(DimensionType.VEC2)),
        new("TEXCOORD_3", new AttributeFormat(DimensionType.VEC2))
    ];

    private VertexColor1Texture4 _portable;
    private Vector4 _raw;

    internal WiiFourLayerVertex(ModelPrimitive primitive, int index)
    {
        var vertex = primitive.Vertices[index];
        var uvs = primitive.WiiFourLayerUvs!;
        _raw = vertex.Color;
        _portable = new VertexColor1Texture4(Vector4.Clamp(_raw, Vector4.Zero, Vector4.One),
            vertex.TexCoord, primitive.SecondaryTexCoords![index], uvs.Uv2[index], uvs.Uv3[index]);
    }

    public readonly int MaxColors => 1;
    public readonly int MaxTextCoords => 4;
    public readonly IEnumerable<string> CustomAttributes => CustomNames;
    readonly IEnumerable<KeyValuePair<string, AttributeFormat>> IVertexReflection.GetEncodingAttributes() => Attributes;
    public readonly Vector4 GetColor(int index) => _portable.GetColor(index);
    public readonly Vector2 GetTexCoord(int index) => _portable.GetTexCoord(index);

    public void SetColor(int setIndex, Vector4 color)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(setIndex, 0);
        _portable.Color = Vector4.Clamp(color, Vector4.Zero, Vector4.One);
    }

    public void SetTexCoord(int setIndex, Vector2 coord)
    {
        switch (setIndex)
        {
            case 0: _portable.TexCoord0 = coord; break;
            case 1: _portable.TexCoord1 = coord; break;
            case 2: _portable.TexCoord2 = coord; break;
            case 3: _portable.TexCoord3 = coord; break;
            default: throw new ArgumentOutOfRangeException(nameof(setIndex));
        }
    }

    public readonly bool TryGetCustomAttribute(string attributeName, out object? value)
    {
        value = attributeName == RawColor ? _raw : null;
        return value is not null;
    }

    public void SetCustomAttribute(string attributeName, object value)
    {
        if (attributeName == RawColor && value is Vector4 color)
        {
            _raw = color;
        }
    }

    public readonly void Validate()
    {
        if (!float.IsFinite(_raw.X) || !float.IsFinite(_raw.Y) || !float.IsFinite(_raw.Z) || !float.IsFinite(_raw.W))
        {
            throw new InvalidDataException("The Wii vertex color is not finite.");
        }
        for (var lane = 0; lane < MaxTextCoords; lane++)
        {
            var uv = GetTexCoord(lane);
            if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
            {
                throw new InvalidDataException($"Wii texture coordinate {lane} is not finite.");
            }
        }
    }

    public readonly VertexMaterialDelta Subtract(IVertexMaterial baseValue) => _portable.Subtract(baseValue);

#pragma warning disable RCS1242 // Implements SharpGLTF's IVertexMaterial contract.
    public void Add(in VertexMaterialDelta delta) => _portable.Add(delta);
#pragma warning restore RCS1242
}
