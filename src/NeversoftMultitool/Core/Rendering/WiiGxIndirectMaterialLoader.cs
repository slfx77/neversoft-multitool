// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

internal sealed record WiiGxIndirectMaterialInputs(WiiGxTextureSampler Base, WiiGxTextureSampler Auxiliary,
    Vector2 BaseDimensions, Vector2 AuxiliaryDimensions, int ScaleS, int ScaleT, int MatrixScale);

/// <summary>Reads proven opaque indirect inputs; runtime lighting and coordinate matrices remain caller-owned.</summary>
internal sealed class WiiGxIndirectMaterialLoader(ModelRoot model)
{
    private readonly Dictionary<int, WiiGxIndirectMaterialInputs?> _materials = [];
    private readonly WiiGxAuthoredMipLoader _images = new(model);

    internal WiiGxIndirectMaterialInputs? Read(Material material)
    {
        if (!ReferenceEquals(material.LogicalParent, model))
        {
            return null;
        }
        if (_materials.TryGetValue(material.LogicalIndex, out var cached))
        {
            return cached;
        }
        WiiGxIndirectMaterialInputs? result;
        try
        {
            result = ReadInputs(material);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            // An optional descriptor or embedded image may be damaged. Keep the ordinary GLB material available.
            result = null;
        }
        _materials.Add(material.LogicalIndex, result);
        return result;
    }

    private WiiGxIndirectMaterialInputs? ReadInputs(Material material)
    {
        if (material is not { Alpha: AlphaMode.OPAQUE, Extras: JsonObject extras } ||
            extras[WiiGxIndirectExport.MaterialKey] is not JsonObject state ||
            !Value(state["kind"], out string? kind) || kind != "wii_gx_indirect_inputs" ||
            !Value(state["runtimeLightingRequired"], out bool lighting) || !lighting ||
            !Value(state["lightingLookupChecksum"], out uint checksum) || checksum != 0xAA49E0D7u ||
            !Value(state["scaleS"], out int scaleS) || !Value(state["scaleT"], out int scaleT) ||
            !Value(state["matrixScale"], out int matrixScale) || matrixScale is < 15 or > 17 ||
            !((scaleS == 0 && scaleT == 0) || (scaleS == 1 && scaleT == 1 && matrixScale == 15)) ||
            state["base"] is not JsonObject diffuse || state["auxiliary"] is not JsonObject auxiliary ||
            ReadTexture(material, diffuse, isBase: true) is not { } first ||
            ReadTexture(material, auxiliary, isBase: false) is not { } second)
        {
            return null;
        }
        return new(first.Sampler, second.Sampler, first.Dimensions, second.Dimensions, scaleS, scaleT, matrixScale);
    }

    private (WiiGxTextureSampler Sampler, Vector2 Dimensions)? ReadTexture(Material material, JsonObject input, bool isBase)
    {
        if (!Value(input["texture"], out int index) || (uint)index >= (uint)model.LogicalTextures.Count ||
            !Value(input["mipChain"], out int chain) || chain < 0 ||
            !Value(input["mode0"], out uint mode0) || mode0 != (isBase ? 0x01C0B5u : 0x0020D5u) ||
            !Value(input["mode1"], out uint mode1) || mode1 is not (0x3000 or 0x4000 or 0x5000))
        {
            return null;
        }
        var texture = model.LogicalTextures[index];
        if (isBase && (material.FindChannel("BaseColor") is not { Texture: { } baseMap, TextureCoordinate: 0 } ||
                       !ReferenceEquals(baseMap.PrimaryImage, texture.PrimaryImage)))
        {
            return null;
        }
        var maxMip = (int)(mode1 >> 12);
        if (_images.Read(texture, chain, maxMip) is not { } levels)
        {
            return null;
        }
        return (new WiiGxTextureSampler(levels, mode0, mode1), new Vector2(levels[0].Width, levels[0].Height));
    }

    private static bool Value<T>(JsonNode? node, out T value)
    {
        if (node is JsonValue json && json.TryGetValue(out value!))
        {
            return true;
        }
        value = default!;
        return false;
    }
}
