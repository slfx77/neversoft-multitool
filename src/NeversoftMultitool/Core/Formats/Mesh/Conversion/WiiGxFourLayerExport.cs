// SPDX-License-Identifier: 0BSD
using System.Text.Json.Nodes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record WiiGxFourLayerTexture(int TextureIndex, bool Clamp, float LodBias, IReadOnlyList<WiiGxCoverageMip> MipLevels)
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["texture"] = TextureIndex,
        ["clamp"] = Clamp,
        ["lodBias"] = LodBias,
        ["maxMip"] = MipLevels.Count - 1,
        ["mipChain"] = MipLevels.Count > 1 ? TextureIndex : null
    };
}

internal sealed record NgcWiiFourLayerRenderMetadata(IReadOnlyList<WiiGxFourLayerTexture> Layers, float UVelocity)
    : NativeRenderMetadata("wii_gx_four_layer")
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["uVelocity"] = UVelocity,
        ["layers"] = Layers.Select(static layer => layer.ToDictionary()).ToArray()
    };
}

internal static class WiiGxFourLayerExport
{
    internal const string MaterialKey = "neversoftWiiGxFourLayer";

    internal static void ResolveGlbTextures(ModelRoot model, ModelDocument document)
    {
        var assigned = new Dictionary<int, int>();
        foreach (var material in model.LogicalMaterials)
        {
            if (material.Extras?[MaterialKey]?["layers"] is not JsonArray layers)
            {
                continue;
            }

            foreach (var layer in layers.OfType<JsonObject>())
            {
                var source = layer["texture"]!.GetValue<int>();
                if (!assigned.TryGetValue(source, out var target))
                {
                    if ((uint)source >= (uint)document.Textures.Count ||
                        document.Textures[source].PngBytes is not { Length: > 0 } png)
                    {
                        throw new InvalidDataException("A Wii four-layer material lost an original texture.");
                    }

                    var wrap = layer["clamp"]!.GetValue<bool>() ? TextureWrapMode.CLAMP_TO_EDGE : TextureWrapMode.REPEAT;
                    var filter = layer["maxMip"]!.GetValue<int>() > 0
                        ? TextureMipMapFilter.LINEAR_MIPMAP_NEAREST : TextureMipMapFilter.LINEAR;
                    var sampler = model.UseTextureSampler(wrap, wrap, filter, TextureInterpolationFilter.LINEAR);
                    target = model.UseTexture(model.UseImage(new MemoryImage(png)), sampler).LogicalIndex;
                    assigned.Add(source, target);
                }
                layer["texture"] = target;
            }
        }
    }
}
