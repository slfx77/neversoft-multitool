using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Reads Project 8's PS3 v3 material list, independently of mesh order.
///     Offsets are relative to the list or its individual property block, never
///     to the geometry/VRAM payload. Work is O(M log M + P) for M records and P
///     shader inputs; storage is O(M + P), bounded by the material-list extent.
/// </summary>
internal static class NextGenPs3Materials
{
    private const int ListStart = 0x20;
    private const int RecordStart = ListStart + 0x10;
    internal const int RecordSize = 0x414;
    private const int PropertyHeaderSize = 0x50;

    /// <summary>
    ///     Optional enrichment must not withdraw otherwise valid geometry or its
    ///     editable rig. A malformed material list retains the previous untextured
    ///     recovery; the strict reader remains available for diagnostics/tests.
    /// </summary>
    internal static Dictionary<uint, XbxMaterial>? ReadOptional(byte[] data)
    {
        try
        {
            return Read(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Returns null for a different material dialect or an empty geometry-only
    ///     list. Recognized lists are validated completely before publication.
    /// </summary>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="InvalidDataException">A recognized list is malformed.</exception>
    internal static Dictionary<uint, XbxMaterial>? Read(byte[] data) => ReadList(data, false, default);

    internal static Dictionary<uint, XbxMaterial>? ReadList(byte[] data, bool park, CancellationToken token)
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
        var recordsEnd = RecordStart + count * RecordSize;
        Require(recordsEnd <= listEnd, "record table exceeds its list");
        var propertyOffsets = new int[count];
        for (var i = 0; i < count; i++)
        {
            propertyOffsets[i] = Offset(U32(data, RecordStart + i * RecordSize + 0x40C),
                ListStart, listEnd);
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
            var record = RecordStart + i * RecordSize;
            var checksum = U32(data, record);
            var start = propertyOffsets[i];
            var end = ends[start];
            var material = park
                ? P8Ps3ParkMaterials.ReadRecord(data, checksum, record, start, end, i == count - 1 && end == listEnd)
                : ReadSkinMaterial(checksum, ReadInputs(data, start, end));
            Require(result.TryAdd(checksum, material), "material checksum is duplicated");
        }

        return result;
    }

    internal static NextGenPs3MaterialInfo ReadInputs(byte[] data, int start, int end)
    {
        Require(end - start >= PropertyHeaderSize, "property block is too short");
        Require(U32(data, start) == 0xBEEF0B0E, "property block signature is invalid");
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

        var vertex = Vectors(data, vertexRange);
        var pixel = Vectors(data, pixelRange);
        var state = new uint[12];
        for (var i = 0; i < state.Length; i++)
        {
            state[i] = U32(data, start + 0x20 + i * 4);
        }

        return new NextGenPs3MaterialInfo(shader, Array.AsReadOnly(textures), Array.AsReadOnly(vertex),
            Array.AsReadOnly(pixel), Array.AsReadOnly(state), null);
    }

    private static XbxMaterial ReadSkinMaterial(uint checksum, NextGenPs3MaterialInfo inputs)
    {
        // Original PS3 materiallibrary.bin.ps3 names both templates and maps
        // source samples to m_TopSampler. SkinShader: sample 1 / m_d vector 5;
        // NormalMapCharacter_SeperateChannels: sample 0 / m_d vector 1.
        // Their normal/diffuse order differs; texture appearance is not a key.
        var (diffuse, colorIndex) = inputs.ShaderChecksum switch
        {
            0x852105C8 => (1, 5),
            0xCC90770A => (0, 1),
            _ => (-1, -1)
        };
        var known = diffuse >= 0;
        Require(!known || (diffuse < inputs.TextureChecksums.Count && colorIndex < inputs.PixelProperties.Count),
            "known shader lacks its declared diffuse inputs");
        var color = known ? inputs.PixelProperties[colorIndex] : Vector4.One;
        Require(!known || (float.IsFinite(color.X) && float.IsFinite(color.Y)
            && float.IsFinite(color.Z) && float.IsFinite(color.W)), "diffuse color is non-finite");
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            SingleSided = false,
            Passes =
            [
                new XbxPass
                {
                    TextureChecksum = known ? inputs.TextureChecksums[diffuse] : 0,
                    HasColor = known,
                    Color = new Vector3(color.X, color.Y, color.Z),
                    ColorW = color.W
                }
            ],
            NextGenPs3 = inputs with { DiffuseTextureIndex = known ? diffuse : null }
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

    private static bool Overlaps((int Start, int Length) a, (int Start, int Length) b)
    {
        return a.Length != 0 && b.Length != 0 && a.Start < b.Start + b.Length && b.Start < a.Start + a.Length;
    }

    private static Vector4[] Vectors(byte[] data, (int Start, int Length) range)
    {
        var result = new Vector4[range.Length / 16];
        for (var i = 0; i < result.Length; i++)
        {
            var at = range.Start + i * 16;
            result[i] = new Vector4(Float(data, at), Float(data, at + 4),
                Float(data, at + 8), Float(data, at + 12));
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
            throw new InvalidDataException($"PS3 v3 material {message}.");
        }
    }
}
