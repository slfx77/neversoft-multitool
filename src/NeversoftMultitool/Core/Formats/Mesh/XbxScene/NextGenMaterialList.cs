using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Bounded v3 material tables and detached shader inputs shared by the two platform layouts.</summary>
internal static class NextGenMaterialList
{
    private const int ListStart = 0x20;
    private const int RecordStart = ListStart + 0x10;
    private const int PropertyHeaderSize = 0x50;

    internal readonly record struct Inputs(uint ShaderChecksum, IReadOnlyList<uint> TextureChecksums,
        IReadOnlyList<Vector4> VertexProperties, IReadOnlyList<Vector4> PixelProperties,
        IReadOnlyList<uint> RenderState);

    internal static Dictionary<uint, XbxMaterial>? Read(byte[] data, int recordSize, int propertyField,
        Func<uint, int, int, int, bool, XbxMaterial> readMaterial, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(data);
        token.ThrowIfCancellationRequested();
        if (data.Length < RecordStart || data[ListStart] != 3 || data[ListStart + 1] != 0x10)
        {
            return null;
        }
        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(ListStart + 2));
        if (count == 0)
        {
            return null;
        }
        var listEnd = Offset(U32(data, ListStart + 4), ListStart, data.Length);
        var recordsEnd = RecordStart + count * recordSize;
        Require(recordsEnd <= listEnd, "record table exceeds its list");
        var propertyOffsets = new int[count];
        for (var i = 0; i < count; i++)
        {
            propertyOffsets[i] = Offset(U32(data, RecordStart + i * recordSize + propertyField), ListStart, listEnd);
            Require(propertyOffsets[i] >= recordsEnd, "property block overlaps the records");
        }
        var sortedOffsets = propertyOffsets.Order().ToArray();
        var ends = new Dictionary<int, int>(count);
        for (var i = 0; i < count; i++)
        {
            var end = i + 1 == count ? listEnd : sortedOffsets[i + 1];
            Require(end > sortedOffsets[i], "property blocks overlap");
            ends.Add(sortedOffsets[i], end);
        }
        var result = new Dictionary<uint, XbxMaterial>(count);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var record = RecordStart + i * recordSize;
            var checksum = U32(data, record);
            var start = propertyOffsets[i];
            var end = ends[start];
            var material = readMaterial(checksum, record, start, end, i == count - 1 && end == listEnd);
            Require(result.TryAdd(checksum, material), "material checksum is duplicated");
        }
        return result;
    }

    internal static Inputs ReadInputs(byte[] data, int start, int end, uint signature)
    {
        Require(start >= 0 && end <= data.Length && end - start >= PropertyHeaderSize, "property block is too short");
        Require(U32(data, start) == signature, "property block signature is invalid");
        var shader = U32(data, start + 4);
        var textureRange = Range(data, start, end, 8, 4);
        var vertexRange = Range(data, start, end, 16, 16);
        var pixelRange = Range(data, start, end, 24, 16);
        Require(!Overlaps(textureRange, vertexRange) && !Overlaps(textureRange, pixelRange)
            && !Overlaps(vertexRange, pixelRange), "shader input arrays overlap");
        var textures = new uint[textureRange.Length / 4];
        for (var i = 0; i < textures.Length; i++)
        {
            textures[i] = U32(data, textureRange.Start + i * 4);
        }
        var state = new uint[12];
        for (var i = 0; i < state.Length; i++)
        {
            state[i] = U32(data, start + 0x20 + i * 4);
        }
        return new Inputs(shader, Array.AsReadOnly(textures), Array.AsReadOnly(Vectors(data, vertexRange)),
            Array.AsReadOnly(Vectors(data, pixelRange)), Array.AsReadOnly(state));
    }

    internal static XbxPass DiffusePass(Inputs inputs, int diffuse, int colorIndex)
    {
        var known = diffuse >= 0;
        Require(!known || (diffuse < inputs.TextureChecksums.Count && colorIndex < inputs.PixelProperties.Count),
            "known shader lacks its declared diffuse inputs");
        var color = known ? inputs.PixelProperties[colorIndex] : Vector4.One;
        Require(!known || (float.IsFinite(color.X) && float.IsFinite(color.Y)
            && float.IsFinite(color.Z) && float.IsFinite(color.W)), "diffuse color is non-finite");
        return new XbxPass
        {
            TextureChecksum = known ? inputs.TextureChecksums[diffuse] : 0,
            HasColor = known,
            Color = new Vector3(color.X, color.Y, color.Z),
            ColorW = color.W
        };
    }

    private static (int Start, int Length) Range(byte[] data, int start, int end, int field, int stride)
    {
        var count = U32(data, start + field);
        var offset = Offset(U32(data, start + field + 4), start, end);
        var length = (long)count * stride;
        Require(offset >= start + PropertyHeaderSize && length <= end - offset,
            "shader input array exceeds its property block");
        return (offset, (int)length);
    }

    private static bool Overlaps((int Start, int Length) a, (int Start, int Length) b) =>
        a.Length != 0 && b.Length != 0 && a.Start < b.Start + b.Length && b.Start < a.Start + a.Length;

    private static Vector4[] Vectors(byte[] data, (int Start, int Length) range)
    {
        var result = new Vector4[range.Length / 16];
        for (var i = 0; i < result.Length; i++)
        {
            var at = range.Start + i * 16;
            result[i] = new Vector4(Float(data, at), Float(data, at + 4), Float(data, at + 8), Float(data, at + 12));
        }
        return result;
    }

    private static float Float(byte[] data, int at) => BitConverter.UInt32BitsToSingle(U32(data, at));
    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at, 4));

    private static int Offset(uint relative, int start, int end)
    {
        var value = (long)start + relative;
        Require(value <= end, "offset exceeds its owner");
        return (int)value;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException($"Next-gen v3 material {message}.");
        }
    }
}
