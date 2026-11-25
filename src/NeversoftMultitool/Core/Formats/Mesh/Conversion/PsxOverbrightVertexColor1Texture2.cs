using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves packet color and pulse flags alongside two authored float UV sets.</summary>
internal record struct PsxOverbrightVertexColor1Texture2 : IVertexCustom
{
    private static readonly KeyValuePair<string, AttributeFormat>[] EncodingAttributes =
    [
        .. ((IVertexReflection)default(PsxOverbrightVertexColor1Texture1)).GetEncodingAttributes(),
        new("TEXCOORD_1", new AttributeFormat(DimensionType.VEC2))
    ];

    private PsxOverbrightVertexColor1Texture1 _primary;
    private Vector2 _secondary;

    internal PsxOverbrightVertexColor1Texture2(ModelVertex vertex, Vector2 secondary)
    {
        _primary = new(vertex);
        _secondary = secondary;
    }

    public readonly int MaxColors => _primary.MaxColors;
    public readonly int MaxTextCoords => 2;
    public readonly IEnumerable<string> CustomAttributes => _primary.CustomAttributes;
    readonly IEnumerable<KeyValuePair<string, AttributeFormat>> IVertexReflection.GetEncodingAttributes() => EncodingAttributes;
    public readonly Vector4 GetColor(int index) => _primary.GetColor(index);
    public void SetColor(int setIndex, Vector4 color) => _primary.SetColor(setIndex, color);
    public readonly Vector2 GetTexCoord(int index) => index == 1 ? _secondary : _primary.GetTexCoord(index);
    public void SetTexCoord(int setIndex, Vector2 coord)
    {
        if (setIndex == 1)
        {
            _secondary = coord;
        }
        else
        {
            _primary.SetTexCoord(setIndex, coord);
        }
    }
    public readonly bool TryGetCustomAttribute(string attributeName, out object? value) =>
        _primary.TryGetCustomAttribute(attributeName, out value);
    public void SetCustomAttribute(string attributeName, object value) => _primary.SetCustomAttribute(attributeName, value);
    public readonly void Validate()
    {
        _primary.Validate();
        if (!float.IsFinite(_secondary.X) || !float.IsFinite(_secondary.Y))
        {
            throw new InvalidOperationException("The second texture coordinates must be finite.");
        }
    }
    public readonly VertexMaterialDelta Subtract(IVertexMaterial baseValue) =>
        new(_primary.PortableColor - baseValue.GetColor(0), Vector4.Zero, _primary.TexCoord - baseValue.GetTexCoord(0),
            _secondary - baseValue.GetTexCoord(1));

#pragma warning disable RCS1242 // Implements SharpGLTF's IVertexMaterial contract.
    public void Add(in VertexMaterialDelta delta)
    {
        _primary.Add(delta);
        _secondary += delta.TexCoord1Delta;
    }
#pragma warning restore RCS1242
}
