// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the original texture and coverage levels for the four-layer Wii material.</summary>
internal sealed class NgcWiiFourLayerTextureBank
{
    private readonly Dictionary<NgcWiiLayer, IReadOnlyList<WiiGxCoverageMip>> _levels = [];

    internal static NgcWiiFourLayerTextureBank? Read(ReadOnlySpan<byte> data, NgcWiiMaterialBindings? bindings,
        IReadOnlyList<Ps2Texture> textures, IReadOnlyDictionary<uint, NgcSeparateRgba8Image>? separateImages)
    {
        if (bindings is not { FourLayers.Count: > 0 } || !NgcTexFile.TryReadHeader(data, out var header, out _))
        {
            return null;
        }

        var result = new NgcWiiFourLayerTextureBank();
        foreach (var layer in bindings.FourLayers.Values.SelectMany(binding => binding.Layers).Distinct())
        {
            var ordinal = layer.TextureOrdinal;
            if (ordinal == 0 || ordinal > textures.Count || ordinal > header.TextureCount ||
                !NgcTexFile.TryReadEntry(data, header, (int)ordinal - 1, out var entry, out _) ||
                entry.Width != layer.Width || entry.Height != layer.Height || entry.FormatA != layer.Format ||
                entry.MipCount != layer.MaxMip + 1 || (entry.AlphaOffset >= 0) != layer.UsesSeparateGreen)
            {
                continue;
            }

            var levels = entry.FormatA == 14
                ? ReadCmpr(data, header, entry)
                : ReadRgba8(entry, layer, textures[(int)ordinal - 1], separateImages);
            if (levels is not null)
            {
                result._levels.Add(layer, levels);
            }
        }
        return result;
    }

    internal bool TryApply(ModelDocument document, RenderMaterial material, ConsoleScene scene,
        XbxMaterial source, NgcWiiFourLayer binding, IReadOnlyList<Ps2Texture> textures, string? texturePrefix)
    {
        if (source.Passes.Length != binding.Layers.Count || binding.Layers.Any(layer => !_levels.ContainsKey(layer)) ||
            scene.Sectors.SelectMany(sector => sector.Meshes).Any(mesh => mesh.MaterialChecksum == source.Checksum &&
                !WiiFourLayerUvs.HasCompleteCoordinates(mesh)))
        {
            return false;
        }

        var layers = new WiiGxFourLayerTexture[binding.Layers.Count];
        for (var pass = 0; pass < layers.Length; pass++)
        {
            var input = binding.Layers[pass];
            var texture = textures[(int)input.TextureOrdinal - 1];
            var levels = _levels[input];
            var channel = input.UsesSeparateGreen ? "green" : "alpha";
            var wrap = input.Clamp ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
            var name = $"{texturePrefix}wii_tex_{texture.Checksum:X8}_{input.TextureOrdinal}_layer_{channel}";
            var slot = ModelDocumentGeometryAdapter.AddTexture(document, name, levels[0].GetPngBytes(), texture.Checksum,
                wrap, wrap, distinguishChecksumVariantsByContent: true, distinguishChecksumVariantsByName: true);
            layers[pass] = new WiiGxFourLayerTexture(slot, input.Clamp, input.LodBias, levels);
        }

        material.TextureIndex = layers[0].TextureIndex;
        material.AlphaMode = ModelAlphaMode.Blend;
        material.NativeMetadata.Add(new NgcWiiFourLayerRenderMetadata(layers, binding.UVelocity));
        return true;
    }

    private static IReadOnlyList<WiiGxCoverageMip>? ReadCmpr(ReadOnlySpan<byte> data, NgcTexHeader header, NgcTexEntry entry)
    {
        var levelBytes = ((entry.Width + 7) / 8) * ((entry.Height + 7) / 8) * 32;
        if (entry.MipCount != 1 || entry.DataSize != levelBytes || entry.WidthPadding != 0 || entry.HeightPadding != 0)
        {
            return null;
        }

        var color = NgcTexCmprDecoder.DecodeToRgba(data.Slice(entry.DataOffset, levelBytes), entry.Width, entry.Height,
            useGxPalette: true);
        if (entry.AlphaOffset >= 0)
        {
            var sideEnd = (long)entry.AlphaOffset + levelBytes;
            var colorEnd = (long)entry.DataOffset + levelBytes;
            var metadataEnd = header.MetadataOffset + (long)header.TextureCount * 32;
            if (entry.AlphaOffset < 8 || sideEnd > data.Length ||
                (entry.AlphaOffset < colorEnd && sideEnd > entry.DataOffset) ||
                (entry.AlphaOffset < metadataEnd && sideEnd > header.MetadataOffset))
            {
                return null;
            }
            var side = NgcTexCmprDecoder.DecodeToRgba(data.Slice(entry.AlphaOffset, levelBytes), entry.Width, entry.Height,
                useGxPalette: true);
            WiiGxCoverageMip.CopyChannelToAlpha(color, side, 1);
        }
        NgcTexFile.FlipRows(color, entry.Width, entry.Height);
        return [new WiiGxCoverageMip(entry.Width, entry.Height, color)];
    }

    private static IReadOnlyList<WiiGxCoverageMip>? ReadRgba8(NgcTexEntry entry, NgcWiiLayer layer, Ps2Texture texture,
        IReadOnlyDictionary<uint, NgcSeparateRgba8Image>? separateImages)
    {
        if (entry is not { FormatA: 6, FormatB: 12 } || texture.Pixels is not { } pixels)
        {
            return null;
        }
        if (!layer.UsesSeparateGreen)
        {
            return entry.MipCount == 1 ? [new WiiGxCoverageMip(entry.Width, entry.Height, pixels)] : null;
        }
        return separateImages?.TryGetValue(layer.TextureOrdinal, out var image) == true &&
               image.Levels.Count == entry.MipCount && ReferenceEquals(image.Levels[0].Color, pixels)
            ? image.Levels.Select(level => WiiGxCoverageMip.Project(level, 1)).ToArray()
            : null;
    }
}
