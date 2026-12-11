// SPDX-License-Identifier: 0BSD
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record WiiGxIndirectTexture(int TextureIndex, NgcWiiIndirectSampler Sampler, IReadOnlyList<WiiGxCoverageMip> MipLevels)
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["texture"] = TextureIndex,
        ["mipChain"] = TextureIndex,
        ["mode0"] = Sampler.Mode0,
        ["mode1"] = Sampler.Mode1
    };
}

internal sealed record NgcWiiIndirectInputsMetadata(NgcWiiIndirectMaterial Source, WiiGxIndirectTexture Base, WiiGxIndirectTexture Auxiliary)
    : NativeRenderMetadata("wii_gx_indirect_inputs")
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["base"] = Base.ToDictionary(),
        ["auxiliary"] = Auxiliary.ToDictionary(),
        ["scaleS"] = Source.IndirectScaleS,
        ["scaleT"] = Source.IndirectScaleT,
        ["matrixScale"] = Source.MatrixScale,
        ["lightingLookupChecksum"] = 0xAA49E0D7u,
        ["runtimeLightingRequired"] = true
    };
}

/// <summary>Exports original indirect material inputs for inspection and subsequent GX rendering.</summary>
internal static class WiiGxIndirectExport
{
    internal const string MaterialKey = "neversoftWiiGxIndirectInputs";

    internal static void ResolveGlbTextures(ModelRoot model, ModelDocument document)
    {
        var assigned = new Dictionary<(int Slot, TextureMipMapFilter Filter), int>();
        foreach (var material in model.LogicalMaterials)
        {
            if (material.Extras?[MaterialKey] is not JsonObject state)
            {
                continue;
            }

            Bind(state["base"]!.AsObject());
            Bind(state["auxiliary"]!.AsObject());
        }

        void Bind(JsonObject input)
        {
            var source = input["texture"]!.GetValue<int>();
            var filter = (input["mode0"]!.GetValue<uint>() & 0x60) == 0x40
                ? TextureMipMapFilter.LINEAR_MIPMAP_LINEAR : TextureMipMapFilter.LINEAR_MIPMAP_NEAREST;
            if (!assigned.TryGetValue((source, filter), out var target))
            {
                if ((uint)source >= (uint)document.Textures.Count || document.Textures[source].PngBytes is not { Length: > 0 } png)
                {
                    throw new InvalidDataException("A Wii indirect material lost an original texture input.");
                }

                var sampler = model.UseTextureSampler(TextureWrapMode.REPEAT, TextureWrapMode.REPEAT, filter,
                    TextureInterpolationFilter.LINEAR);
                target = model.UseTexture(model.UseImage(new MemoryImage(png)), sampler).LogicalIndex;
                assigned.Add((source, filter), target);
            }
            input["texture"] = target;
        }
    }
}
