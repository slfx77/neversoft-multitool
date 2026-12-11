// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Reads the Wii four-layer descriptor and its owned authored mip images within one GLB.</summary>
internal sealed class WiiGxFourLayerLoader(ModelRoot model, float seconds)
{
    private readonly Dictionary<int, WiiGxFourLayerTexture[]?> _materials = [];
    private readonly WiiGxAuthoredMipLoader _images = new(model);
    private readonly float _offset = WiiGxFourLayerRaster.Scroll(seconds);

    internal WiiGxFourLayerRaster? Read(MeshPrimitive primitive, int count, Matrix4x4 world)
    {
        if (primitive.Material is not { Alpha: AlphaMode.BLEND, Extras: JsonObject extras } material ||
            extras[WiiGxFourLayerExport.MaterialKey] is not JsonObject state ||
            primitive.GetVertexAccessor(PsxOverbrightVertexColor1Texture1.AttributeName) is not
                { Dimensions: DimensionType.VEC4 } color || color.Count != count)
        {
            return null;
        }

        if (!_materials.TryGetValue(material.LogicalIndex, out var layers))
        {
            layers = ReadLayers(material, state);
            _materials.Add(material.LogicalIndex, layers);
        }
        if (layers is null)
        {
            return null;
        }
        var coordinates = new IReadOnlyList<Vector2>[4];
        for (int i = 0; i < coordinates.Length; i++)
        {
            if (primitive.GetVertexAccessor($"TEXCOORD_{i}") is not { Dimensions: DimensionType.VEC2 } uv ||
                uv.Count != count)
            {
                return null;
            }
            coordinates[i] = uv.AsVector2Array();
        }
        var corners = new WiiFourLayerCorner[count];
        for (int i = 0; i < count; i++)
        {
            for (int j = 0; j < coordinates.Length; j++)
            {
                var uv = coordinates[j][i];
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                {
                    return null;
                }
            }
            corners[i] = new(coordinates[0][i], coordinates[1][i], coordinates[2][i], coordinates[3][i]);
        }
        return new WiiGxFourLayerRaster(layers, corners, world.GetDeterminant() < 0, _offset);
    }

    private WiiGxFourLayerTexture[]? ReadLayers(Material material, JsonObject descriptor)
    {
        if (!Value(descriptor["kind"], out string? kind) || kind != "wii_gx_four_layer" ||
            !Value(descriptor["uVelocity"], out float velocity) || velocity != -1f ||
            descriptor["layers"] is not JsonArray { Count: 4 } inputs)
        {
            return null;
        }
        ReadOnlySpan<float> biases = [127f / 32f, 0f, -4f, 127f / 32f];
        var result = new WiiGxFourLayerTexture[4];
        for (int i = 0; i < inputs.Count; i++)
        {
            if (inputs[i] is not JsonObject layer ||
                !Value(layer["texture"], out int index) || (uint)index >= (uint)model.LogicalTextures.Count ||
                !Value(layer["clamp"], out bool clamp) || clamp != (i >= 2) ||
                !Value(layer["lodBias"], out float bias) || bias != biases[i] ||
                !Value(layer["maxMip"], out int maxMip) || maxMip != (i == 2 ? 2 : 0))
            {
                return null;
            }
            var chain = -1;
            if (maxMip == 0 ? layer["mipChain"] is not null : !Value(layer["mipChain"], out chain) || chain < 0)
            {
                return null;
            }
            var texture = model.LogicalTextures[index];
            if (i == 0 && (material.FindChannel("BaseColor") is not { Texture: { } baseMap, TextureCoordinate: 0 } ||
                           !ReferenceEquals(baseMap.PrimaryImage, texture.PrimaryImage)))
            {
                return null;
            }
            if (_images.Read(texture, chain, maxMip) is not { } levels)
            {
                return null;
            }
            result[i] = new(levels, clamp, bias);
        }
        return result;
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
