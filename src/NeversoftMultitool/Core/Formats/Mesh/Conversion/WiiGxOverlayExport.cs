// SPDX-License-Identifier: 0BSD
using System.Text.Json.Nodes;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record NgcWiiOverlayRenderMetadata(int OverlayTextureIndex) : NativeRenderMetadata("wii_gx_overlay")
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["overlayTexture"] = OverlayTextureIndex,
        ["cullFront"] = true,
        ["depthWrite"] = true
    };
}

internal static class WiiGxOverlayExport
{
    internal const string MaterialKey = "neversoftWiiGxOverlay";

    internal static void ResolveGlbTextures(ModelRoot model, ModelDocument document)
    {
        var textureSlots = new Dictionary<int, int>();
        foreach (var material in model.LogicalMaterials)
        {
            if (material.Extras is not JsonObject extras || extras[MaterialKey] is not JsonObject state)
            {
                continue;
            }

            // The material carries an internal model texture slot until the scene builder has assigned glTF slots.
            var index = state["overlayTexture"]!.GetValue<int>();
            if (!textureSlots.TryGetValue(index, out var textureSlot))
            {
                if ((uint)index >= (uint)document.Textures.Count || document.Textures[index].PngBytes is not { Length: > 0 } png)
                {
                    throw new InvalidDataException("The Wii overlay lost its original texture binding.");
                }

                var sampler = model.UseTextureSampler(TextureWrapMode.REPEAT, TextureWrapMode.REPEAT,
                    TextureMipMapFilter.LINEAR, TextureInterpolationFilter.LINEAR);
                textureSlot = model.UseTexture(model.UseImage(new MemoryImage(png)), sampler).LogicalIndex;
                textureSlots.Add(index, textureSlot);
            }
            state["overlayTexture"] = textureSlot;
        }
    }
}
