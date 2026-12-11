// SPDX-License-Identifier: 0BSD
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed class WiiGxCoverageMip(int width, int height, byte[] rgba)
{
    private readonly Lazy<byte[]> _png = new(() => ImageWriter.WritePngToMemory(width, height, rgba));

    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal byte[] Rgba { get; } = rgba;
    internal byte[] GetPngBytes() => _png.Value;

    internal static WiiGxCoverageMip Project(NgcSeparateRgba8Mip level, int channel)
    {
        var color = level.Color.ToArray();
        CopyChannelToAlpha(color, level.Side, channel);
        return new WiiGxCoverageMip(level.Width, level.Height, color);
    }

    internal static void CopyChannelToAlpha(Span<byte> color, ReadOnlySpan<byte> source, int channel)
    {
        for (var index = 0; index < color.Length; index += 4)
        {
            color[index + 3] = source[index + channel];
        }
    }
}

/// <summary>Publishes original Wii color and coverage at every authored level of a qualified draw.</summary>
internal static class WiiGxCoverageMipExport
{
    internal const string LibraryKey = "neversoftWiiCoverageMipChains";
    internal const string MaterialKey = "neversoftWiiCoverageMipChain";

    internal static Dictionary<int, IReadOnlyList<WiiGxCoverageMip>> Collect(ModelDocument document)
    {
        var chains = new Dictionary<int, IReadOnlyList<WiiGxCoverageMip>>();
        foreach (var material in document.Materials)
        {
            if (material.NativeMetadata.OfType<NgcWiiIndirectInputsMetadata>().FirstOrDefault() is { } indirect)
            {
                Add(indirect.Base.TextureIndex, indirect.Base.MipLevels);
                Add(indirect.Auxiliary.TextureIndex, indirect.Auxiliary.MipLevels);
            }
            if (material.NativeMetadata.OfType<NgcWiiFourLayerRenderMetadata>().FirstOrDefault() is { } fourLayer)
            {
                foreach (var layer in fourLayer.Layers)
                {
                    Add(layer.TextureIndex, layer.MipLevels);
                }
            }
            var coverage = material.NativeMetadata.OfType<NgcWiiCoverageRenderMetadata>().FirstOrDefault();
            if (coverage is not { MipLevels.Count: > 1 })
            {
                continue;
            }

            if (material.TextureIndex is not { } index)
            {
                throw new InvalidDataException("Wii coverage mip zero lost its bound portable texture.");
            }
            Add(index, coverage.MipLevels);
        }
        return chains;

        void Add(int index, IReadOnlyList<WiiGxCoverageMip> levels)
        {
            if (levels.Count <= 1)
            {
                return;
            }
            if ((uint)index >= (uint)document.Textures.Count || document.Textures[index].PngBytes is not { } png ||
                !png.AsSpan().SequenceEqual(levels[0].GetPngBytes()))
            {
                throw new InvalidDataException("Wii coverage mip zero lost its bound portable texture.");
            }
            if (!chains.TryAdd(index, levels) && !SameLevels(chains[index], levels))
            {
                throw new InvalidDataException("Different Wii coverage mip chains share the same texture slot.");
            }
        }
    }

    internal static void WriteSceneExtras(JsonObject extras, ModelRoot model, ModelDocument document)
    {
        var used = new SortedSet<int>();
        foreach (var material in model.LogicalMaterials)
        {
            if (material.Extras is JsonObject materialExtras && materialExtras[MaterialKey] is { } index)
            {
                used.Add(index.GetValue<int>());
            }
            if (material.Extras?[WiiGxFourLayerExport.MaterialKey]?["layers"] is JsonArray layers)
            {
                foreach (var layer in layers)
                {
                    if (layer?["mipChain"] is { } chain)
                    {
                        used.Add(chain.GetValue<int>());
                    }
                }
            }
            if (material.Extras?[WiiGxIndirectExport.MaterialKey] is JsonObject indirect)
            {
                used.Add(indirect["base"]!["mipChain"]!.GetValue<int>());
                used.Add(indirect["auxiliary"]!["mipChain"]!.GetValue<int>());
            }
        }
        if (used.Count == 0)
        {
            return;
        }

        var source = Collect(document);
        var chains = new JsonArray();
        foreach (var index in used)
        {
            if (!source.TryGetValue(index, out var mipLevels))
            {
                throw new InvalidDataException("Wii coverage material lost its original mip chain.");
            }
            var levels = new JsonArray();
            foreach (var mip in mipLevels)
            {
                levels.Add((JsonNode)new JsonObject
                {
                    ["width"] = mip.Width,
                    ["height"] = mip.Height,
                    ["png"] = Convert.ToBase64String(mip.GetPngBytes())
                });
            }
            chains.Add((JsonNode)new JsonObject { ["id"] = index, ["levels"] = levels });
        }
        extras[LibraryKey] = new JsonObject { ["version"] = 1, ["chains"] = chains };
    }

    private static bool SameLevels(IReadOnlyList<WiiGxCoverageMip> a, IReadOnlyList<WiiGxCoverageMip> b)
    {
        return ReferenceEquals(a, b) || a.Count == b.Count && a.Zip(b).All(static pair =>
            pair.First.Width == pair.Second.Width && pair.First.Height == pair.Second.Height &&
            pair.First.Rgba.AsSpan().SequenceEqual(pair.Second.Rgba));
    }
}
