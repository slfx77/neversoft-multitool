// SPDX-License-Identifier: 0BSD
using System.Text;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the declared sampler, UV input and pixel constants from the Xbox 360 Default/P0 material pass.</summary>
internal sealed class ProvingGroundXenMaterialLibrary
{
    private const int ShaderSize = 40;
    private const int ParameterSize = 52;
    private const int AnnotationSize = 20;
    private const uint PbNatasLayeredShader = 0xC73EA4C2;
    private readonly byte[] _data;
    private readonly int _origin;
    private readonly int _metadataEnd;
    private readonly Dictionary<uint, int> _shaders = [];
    private readonly Dictionary<uint, ProvingGroundDiffuseBinding> _bindings = [];

    internal ProvingGroundXenMaterialLibrary(byte[] data, CancellationToken token)
    {
        _data = data;
        Require(data.Length >= 24 && data.AsSpan(0, 4).SequenceEqual("MATL"u8) && Word(4) == 2, "header");
        var count = Word(8);
        Require(count > 0 && count <= (data.Length - 24) / 4, "shader directory size");
        _origin = 24 + (int)count * 4;
        Require(Word(_origin - 4) == data.Length - _origin && Word(16) <= data.Length - _origin, "section extent");
        _metadataEnd = _origin + (int)Word(16);

        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var shader = Address(Word(20 + index * 4), ShaderSize);
            var checksum = Word(shader + 8);
            if (BaseSampler(checksum) is not null)
            {
                Require(_shaders.TryAdd(checksum, shader), "duplicate supported diffuse shader");
            }
        }
    }

    internal ProvingGroundDiffuseBinding? FindBase(uint checksum)
    {
        if (BaseSampler(checksum) is not { } diffuseRegister)
        {
            return null;
        }
        if (_bindings.TryGetValue(checksum, out var binding))
        {
            return binding;
        }
        Require(_shaders.TryGetValue(checksum, out var shader), "missing supported diffuse shader");
        Require(Word(shader + 24) == 1, "shader technique count");
        var technique = Address(Word(shader + 28), 20);
        Require(Name(technique) == "Default" && Word(technique + 12) == 1, "Default technique");
        var pass = Address(Word(technique + 16), 72);
        Require(Name(pass) == "P0", "Default pass");
        var parameterCount = Word(pass + 64);
        var parameters = Table(Word(pass + 68), parameterCount, ParameterSize);
        var pixelConstants = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampler = -1;
        string? layer = null;
        for (var index = 0; index < parameterCount; index++)
        {
            var parameter = parameters + index * ParameterSize;
            var name = Name(parameter);
            // Xbox MATL domain 2 is the pixel program; types 0 and 3 are its constants and samplers.
            if (Word(parameter + 24) != 2)
            {
                continue;
            }
            var register = Word(parameter + 28);
            if (Word(parameter + 16) == 0)
            {
                Require(register <= int.MaxValue && pixelConstants.TryAdd(name, (int)register), "pixel constant");
            }
            else if (Word(parameter + 16) == 3 && register == (uint)diffuseRegister &&
                     (name == "m_sampPass0Diffuse" || (diffuseRegister == 0 && name == "m_sampPass1Diffuse")))
            {
                Require(sampler < 0, "ambiguous base sampler");
                sampler = parameter;
                layer = name == "m_sampPass0Diffuse" ? "Pass0" : "Pass1";
                Require(Name(parameter + 8) == $"m_tex{layer}Diffuse", "diffuse texture declaration");
            }
        }
        Require(sampler >= 0, "base diffuse sampler");
        Require(pixelConstants.TryGetValue($"m_ps{layer}MaterialColor", out var color), "base material color");
        binding = ReadCoordinates(checksum, sampler, diffuseRegister, $"m_ps{layer}Tiling", pixelConstants, color);
        _bindings.Add(checksum, binding);
        return binding;
    }

    private ProvingGroundDiffuseBinding ReadCoordinates(uint checksum, int sampler, int diffuseRegister, string tilingName,
        Dictionary<string, int> pixelConstants, int color)
    {
        var count = Word(sampler + 44);
        if (count == 0 && checksum == PbNatasLayeredShader)
        {
            // The original Xbox program exports UV0 in o0.xy and samples s0 at UV0 * c2.x.
            Require(pixelConstants.TryGetValue(tilingName, out var slot) && slot == 2 && color == 1,
                "PB Natas diffuse constants");
            return new(diffuseRegister, 0, slot, color);
        }
        var annotations = Table(Word(sampler + 48), count, AnnotationSize);
        int? uv = null;
        string? tiling = null;
        for (var index = 0; index < count; index++)
        {
            var annotation = annotations + index * AnnotationSize;
            switch (Name(annotation))
            {
                case "UVIn":
                    Require(uv is null && Word(annotation + 8) == 1 && Word(annotation + 12) == 4, "UVIn annotation");
                    var input = Word(Address(Word(annotation + 16), 4));
                    Require(input <= 1, "base diffuse UV input");
                    uv = (int)input;
                    break;
                case "UVTiling":
                    var size = Word(annotation + 12);
                    Require(tiling is null && Word(annotation + 8) == 4 && size is > 0 and <= 128, "UVTiling annotation");
                    var start = Address(Word(annotation + 16), (int)size);
                    Require(_data[start + (int)size - 1] == 0, "UVTiling terminator");
                    tiling = Encoding.ASCII.GetString(_data, start, (int)size - 1);
                    break;
            }
        }
        if (uv is not { } set || tiling is null)
        {
            throw new InvalidDataException("Missing Xbox 360 MATL diffuse coordinates.");
        }
        if (tiling.Length == 0)
        {
            return new(diffuseRegister, set, null, color);
        }
        Require(tiling == tilingName + ".x", "diffuse tiling component");
        Require(pixelConstants.TryGetValue(tilingName, out var constant), "diffuse tiling constant");
        return new(diffuseRegister, set, constant, color);
    }

    private string Name(int field)
    {
        var start = Address(Word(field), 1);
        var length = _data.AsSpan(start, Math.Min(128, _metadataEnd - start)).IndexOf((byte)0);
        Require(length > 0, "parameter name");
        return Encoding.ASCII.GetString(_data, start, length);
    }

    private int Table(uint offset, uint count, int stride)
    {
        Require(count > 0 && count <= (_metadataEnd - _origin) / stride, "table size");
        return Address(offset, (int)count * stride);
    }

    private int Address(uint offset, int length)
    {
        Require((long)offset + length <= _metadataEnd - _origin, "relative pointer");
        return _origin + (int)offset;
    }

    private uint Word(int offset) => ReadUInt32(_data, offset);

    // Verified Default/P0 declarations in the retail Lounge, Warehouse, and prop material tables.
    private static int? BaseSampler(uint checksum) => checksum switch
    {
        // These two programs place their base diffuse after earlier normal and lighting inputs.
        0x6D5FCB35 or 0x9DDE0964 => 3,
        0x0543D52D or 0x1611ED79 or 0x1F7A935A or 0x2269508B or 0x253CD303 or 0x295D9C09 or
        0x300A6423 or 0x3B589F65 or 0x42AE8545 or 0x48F6BA65 or
        0x67AA2AE2 or 0x7244E5BB or 0x92AF2FE3 or 0x976C6B62 or 0x97ACA7E4 or 0xA251CEDF or
        0xA45C7090 or 0xACA0E469 or 0xB52F4CFE or 0xB9DF8FEC or PbNatasLayeredShader or 0xE0AB9772 or 0xF4E6DB51 => 0,
        _ => null
    };

    private static void Require(bool valid, string field)
    {
        if (!valid)
        {
            throw new InvalidDataException($"Invalid Xbox 360 MATL {field}.");
        }
    }
}
