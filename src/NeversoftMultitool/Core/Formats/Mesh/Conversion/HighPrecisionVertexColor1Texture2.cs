using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves both original float UV sets and the ordinary normalized 16-bit vertex color.</summary>
internal record struct HighPrecisionVertexColor1Texture2 : IVertexMaterial
{
    private static readonly KeyValuePair<string, AttributeFormat>[] EncodingAttributes =
    [
        new("COLOR_0", new AttributeFormat(DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, true)),
        new("TEXCOORD_0", new AttributeFormat(DimensionType.VEC2)),
        new("TEXCOORD_1", new AttributeFormat(DimensionType.VEC2))
    ];

    // All three fields participate in record equality, and consequently SharpGLTF's vertex welding.
    private Vector4 _color;
    private Vector2 _uv0;
    private Vector2 _uv1;

    public readonly int MaxColors => 1;
    public readonly int MaxTextCoords => 2;
    readonly IEnumerable<KeyValuePair<string, AttributeFormat>> IVertexReflection.GetEncodingAttributes() => EncodingAttributes;

    public readonly Vector4 GetColor(int index) =>
        index == 0 ? _color : throw new ArgumentOutOfRangeException(nameof(index));

    public readonly Vector2 GetTexCoord(int index) => index switch
    {
        0 => _uv0,
        1 => _uv1,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public void SetColor(int setIndex, Vector4 color)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(setIndex, 0);
        _color = color;
    }

    public void SetTexCoord(int setIndex, Vector2 coord)
    {
        if (setIndex == 0) _uv0 = coord;
        else if (setIndex == 1) _uv1 = coord;
        else throw new ArgumentOutOfRangeException(nameof(setIndex));
    }

    public readonly VertexMaterialDelta Subtract(IVertexMaterial baseValue) =>
        new(_color - baseValue.GetColor(0), Vector4.Zero, _uv0 - baseValue.GetTexCoord(0), _uv1 - baseValue.GetTexCoord(1));

#pragma warning disable RCS1242 // Implements SharpGLTF's IVertexMaterial contract.
    public void Add(in VertexMaterialDelta delta)
    {
        _color += delta.Color0Delta;
        _uv0 += delta.TexCoord0Delta;
        _uv1 += delta.TexCoord1Delta;
    }
#pragma warning restore RCS1242
}
