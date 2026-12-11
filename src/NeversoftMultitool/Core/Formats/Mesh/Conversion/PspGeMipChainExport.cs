using System.Text.Json.Nodes;
using SharpGLTF.Materials;
using SharpGLTF.Schema2;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Exact authored images alongside standard glTF's portable base image.
///     This data contract does not prescribe native GE LOD or lighting arithmetic.
/// </summary>
internal static class PspGeMipChainExport
{
    internal const string LibraryKey = "neversoftPspGeMipChains";
    internal const string MaterialKey = "neversoftPspGeMipChain";
    internal const string BiasKey = "neversoftPspGeMipBias";

    internal static void WriteMaterialExtras(MaterialBuilder builder, ModelTexture texture, int textureIndex,
        PspGeMaterialRenderMetadata? material, uint? inheritedTextureLevel)
    {
        if (texture.NativePspMipLevels is not { } levels)
        {
            return;
        }

        // Exact authored image resources can also come from assets without GE shading metadata.
        GltfModelExporter.SetMaterialExtra(builder, MaterialKey, JsonValue.Create(textureIndex));
        if (levels.Count > 1 && material?.AutomaticMipBias(inheritedTextureLevel) is { } bias)
        {
            GltfModelExporter.SetMaterialExtra(builder, BiasKey, JsonValue.Create(bias));
        }
    }

    // PSP GE texture IDs restart for each part. Only attach levels from the exact geometry that supplied this PNG.
    internal static void Attach(ModelDocument document, PspGeMeshFile source, int firstTexture)
    {
        var local = source.Textures.ToDictionary(t => t.Checksum);
        for (var i = firstTexture; i < document.Textures.Count; i++)
        {
            var texture = document.Textures[i];
            if (texture.NativeChecksum is not { } key || !local.TryGetValue(key, out var original)) continue;
            texture.NativePspMipLevels = original.MipLevels;
            PspGeMipChainExport.Validate(texture);
        }
    }

    internal static void Validate(ModelTexture texture)
    {
        if (texture.NativePspMipLevels is not { } levels)
        {
            return;
        }

        if (levels.Count is < 1 or > 8)
        {
            throw new InvalidDataException("Native PSP mip chain must contain one to eight source levels.");
        }

        var first = levels[0];
        for (var i = 0; i < levels.Count; i++)
        {
            var level = levels[i];
            if (level.Width is < 1 or > 512 || level.Height is < 1 or > 512
                                            || (level.Width & (level.Width - 1)) != 0 ||
                                            (level.Height & (level.Height - 1)) != 0
                                            || level.Width != Math.Max(1, first.Width >> i)
                                            || level.Height != Math.Max(1, first.Height >> i)
                                            || level.Rgba is not { } rgba ||
                                            rgba.Length != checked(level.Width * level.Height * 4))
            {
                throw new InvalidDataException("Native PSP mip chain has missing pixels or inconsistent dimensions.");
            }
        }

        if (texture.PngBytes is not { } png || !png.AsSpan().SequenceEqual(first.GetPngBytes()))
        {
            throw new InvalidDataException("Native PSP mip zero does not match its portable base image.");
        }
    }

    internal static void WriteSceneExtras(JsonObject extras, ModelRoot model, ModelDocument document)
    {
        // A material carries its source texture slot through SceneBuilder.
        // Names and deduplicated glTF base images cannot distinguish chains
        // with identical level zero but independently authored lower levels.
        var used = new SortedSet<int>();
        foreach (var material in model.LogicalMaterials)
        {
            if (material.Extras is not JsonObject metadata || metadata[MaterialKey] == null)
            {
                continue;
            }

            var index = metadata[MaterialKey]!.GetValue<int>();
            if ((uint)index >= document.Textures.Count
                || document.Textures[index].NativePspMipLevels == null)
            {
                throw new InvalidDataException("Native PSP material lost its exact mip resource.");
            }

            used.Add(index);
        }

        if (used.Count == 0)
        {
            return;
        }

        var chains = new JsonArray();
        foreach (var index in used)
        {
            var texture = document.Textures[index];
            Validate(texture);
            var levels = new JsonArray();
            foreach (var mip in texture.NativePspMipLevels!)
            {
                levels.Add((JsonNode)new JsonObject
                {
                    ["width"] = mip.Width,
                    ["height"] = mip.Height,
                    // Embedded data only: no arbitrary external URI fetching.
                    ["png"] = Convert.ToBase64String(mip.GetPngBytes())
                });
            }

            chains.Add((JsonNode)new JsonObject { ["id"] = index, ["levels"] = levels });
        }

        extras[LibraryKey] = new JsonObject { ["version"] = 1, ["chains"] = chains };
    }
}
