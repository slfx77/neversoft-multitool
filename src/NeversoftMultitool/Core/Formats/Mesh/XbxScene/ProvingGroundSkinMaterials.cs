using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Base diffuse inputs from the self-sized v4 skin material records in Proving Ground.</summary>
internal static class ProvingGroundSkinMaterials
{
    internal const uint LayeredSkinShader = 0xE577E1E5;
    private const int List = 0x20;
    private const int FixedSize = 0x100;

    internal static Dictionary<uint, XbxMaterial>? ReadOptional(byte[] data, bool park = false, CancellationToken token = default) =>
        ReadRecords(data, park ? ProvingGroundParkSamplers.Get : SkinBinding, park, xbox: false, token);

    // The two platforms share this big-endian v4 list layout. Each owns its shader declarations.
    internal static Dictionary<uint, XbxMaterial>? ReadRecords(byte[] data, Func<uint, ProvingGroundDiffuseBinding?> resolve,
        bool park, bool xbox, CancellationToken token)
    {
        if (data.Length < List + 16 || data[List] != 4 || data[List + 1] != 0x10 ||
            ReadUInt32(data, List + 8) != 16)
        {
            return null;
        }

        var bytes = ReadUInt32(data, List + 4);
        if (bytes > data.Length - List)
        {
            return null;
        }

        var end = List + (int)bytes;
        var record = List + 16;
        var count = ReadUInt16(data, List + 2);
        var materials = new Dictionary<uint, XbxMaterial>();
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (end - record < FixedSize)
            {
                return null;
            }

            var size = ReadUInt32(data, record + 0xE4);
            if (size < FixedSize || size > end - record)
            {
                return null;
            }

            var checksum = ReadUInt32(data, record);
            var shader = ReadUInt32(data, record + 0xA0);
            var binding = resolve(shader);
            if (park || binding.HasValue)
            {
                var material = ReadDiffuse(data, record, (int)size, checksum, shader, binding, park, xbox);
                if (material == null || !materials.TryAdd(checksum, material))
                {
                    return null;
                }
            }

            record += (int)size;
        }
        return record == end ? materials : null;
    }

    // Each template names its sampler in retail MATERIALLIBRARY.BIN.PS3. The HairShader
    // m_sampDiffuse and SkinShader m_sampPass0Diffuse both use material texture slot 1.
    private static ProvingGroundDiffuseBinding? SkinBinding(uint shader) => shader is
        0x6F3F03F3 or 0x852105C8 or 0xACD09A98 or 0xF650E1A3 or 0x0D02CB67 or LayeredSkinShader or 0x96A8D9B5
        ? new(1, 0, null, 1) : null;

    private static XbxMaterial? ReadDiffuse(byte[] data, int record, int size, uint checksum, uint shader,
        ProvingGroundDiffuseBinding? binding, bool park, bool xbox)
    {
        if (!TryRange(data, record, size, 0xA8, 16, out var vertexStart, out var vertexCount) ||
            !TryRange(data, record, size, 0xB0, 16, out var pixelStart, out var pixelCount) ||
            !TryRange(data, record, size, 0xB8, 4, out var textureStart, out var textureCount) ||
            vertexStart + vertexCount * 16 > pixelStart || pixelStart + pixelCount * 16 > textureStart ||
            binding is { } bound && (bound.Sampler >= textureCount ||
                bound.ColorRegister >= pixelCount || bound.TilingRegister >= pixelCount))
        {
            return null;
        }

        var vertex = Vectors(data, vertexStart, vertexCount);
        var pixel = Vectors(data, pixelStart, pixelCount);
        // m_psDiffuseColor on HairShader and m_psPass0MaterialColor on the skin templates.
        var color = binding?.ColorRegister is { } colorSlot ? pixel[colorSlot] : Vector4.One;
        var tiling = binding?.TilingRegister is { } tilingSlot ? pixel[tilingSlot].X : 1f;
        if (!float.IsFinite(tiling) || !float.IsFinite(color.X) || !float.IsFinite(color.Y) || !float.IsFinite(color.Z) ||
            !float.IsFinite(color.W))
        {
            return null;
        }
        var textures = new uint[textureCount];
        for (var j = 0; j < textures.Length; j++)
        {
            textures[j] = ReadUInt32(data, textureStart + j * 4);
        }
        // Keep the v4 state words in their original order. This profile has its own layout.
        var state = new uint[6];
        for (var j = 0; j < state.Length; j++)
        {
            state[j] = ReadUInt32(data, record + 0xC8 + j * 4);
        }
        // Wibble's first sampler is bound after its packed U/V/W clamp overrides are read.
        var readAddress = xbox && park && shader == ProvingGroundXenMaterialLibrary.WibbleShader &&
            binding is { Sampler: 0 };
        var address = readAddress ? data[record + 0xEA] : 0;
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            SingleSided = false,
            Passes = [new XbxPass
            {
                TextureChecksum = binding is { } diffuse ? textures[diffuse.Sampler] : 0, Color = new Vector3(color.X, color.Y, color.Z),
                ColorW = color.W, HasColor = !xbox || binding.HasValue,
                UAddressing = readAddress ? ThawSceneMeshSupport.ConvertThawAddressMode((uint)address & 1) : 0,
                VAddressing = readAddress ? ThawSceneMeshSupport.ConvertThawAddressMode((uint)address & 2) : 0
            }],
            ProvingGroundDiffuseUv = park ? binding?.UvSet : null,
            ProvingGroundDiffuseTiling = tiling,
            NextGenXen = xbox ? new NextGenXenMaterialInfo(shader, textures, vertex, pixel, state, binding?.Sampler)
            {
                ProvingGroundAlphaReference = data[record + 0xE8],
                ProvingGroundOrderGroup = park ? data[record + 0xE9] : null
            } : null,
            NextGenPs3 = xbox ? null : new NextGenPs3MaterialInfo(shader, textures, vertex, pixel, state, binding?.Sampler)
            {
                ProvingGroundAlphaReference = data[record + 0xE8]
            }
        };
    }

    private static Vector4[] Vectors(byte[] data, int start, int count)
    {
        var values = new Vector4[count];
        for (var i = 0; i < count; i++)
        {
            var p = start + i * 16;
            values[i] = new Vector4(ReadVec3(data, p), ReadSingle(data, p + 12));
        }
        return values;
    }

    private static bool TryRange(byte[] data, int record, int extent, int field, int stride, out int start, out int count)
    {
        var offset = ReadUInt32(data, record + field + 4);
        var length = ReadUInt32(data, record + field);
        start = count = 0;
        if (offset < FixedSize || offset > extent || (long)length * stride > extent - offset)
        {
            return false;
        }
        start = record + (int)offset;
        count = (int)length;
        return true;
    }
}
