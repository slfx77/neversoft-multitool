// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains both authored texture chains for a qualified indirect material.</summary>
internal sealed class NgcWiiIndirectTextureBank
{
    private readonly Dictionary<NgcWiiIndirectSampler, SourceTexture> _textures = [];

    internal static NgcWiiIndirectTextureBank? Read(ReadOnlySpan<byte> data, NgcWiiMaterialBindings? bindings)
    {
        if (bindings is not { Indirect.Count: > 0 } || !NgcTexFile.TryReadHeader(data, out var header, out _))
        {
            return null;
        }

        var bank = new NgcWiiIndirectTextureBank();
        var samplers = bindings.Indirect.Values.SelectMany(binding => new[] { binding.Base, binding.Auxiliary }).Distinct();
        foreach (var sampler in samplers)
        {
            var ordinal = sampler.TextureOrdinal;
            if (ordinal == 0 || ordinal > header.TextureCount ||
                !NgcTexFile.TryReadEntry(data, header, (int)ordinal - 1, out var entry, out _) ||
                !Matches(sampler, entry) || ReadLevels(data, entry) is not { } levels)
            {
                continue;
            }
            bank._textures.Add(sampler, new SourceTexture(entry.Checksum, levels));
        }
        return bank;
    }

    internal bool TryApply(ModelDocument document, RenderMaterial material, ConsoleScene scene, uint materialChecksum,
        NgcWiiIndirectMaterial binding, string? texturePrefix)
    {
        if (!_textures.TryGetValue(binding.Base, out var diffuse) || !_textures.TryGetValue(binding.Auxiliary, out var auxiliary))
        {
            return false;
        }

        var usesBasis = false;
        foreach (var mesh in scene.Sectors.SelectMany(sector => sector.Meshes).Where(mesh => mesh.MaterialChecksum == materialChecksum))
        {
            if (!WiiGxBasisGeometry.HasCompleteBasis(mesh) || Array.Exists(mesh.Vertices, static vertex => vertex.HasSkinData))
            {
                return false;
            }
            usesBasis = true;
        }
        if (!usesBasis)
        {
            return false;
        }

        var primary = Bind(document, texturePrefix, binding.Base, diffuse);
        var offset = Bind(document, texturePrefix, binding.Auxiliary, auxiliary);
        material.TextureIndex = primary.TextureIndex;
        material.AlphaMode = ModelAlphaMode.Opaque;
        material.NativeMetadata.Add(new NgcWiiIndirectInputsMetadata(binding, primary, offset));
        return true;
    }

    private static bool Matches(NgcWiiIndirectSampler sampler, NgcTexEntry entry)
    {
        var maxLod = (int)((sampler.Mode1 >> 8) & 0xFF);
        return entry.Width == sampler.Width && entry.Height == sampler.Height && entry.FormatA == sampler.Format &&
               (entry.FormatA, entry.FormatB) is (14, 12) or (14, 4) or (3, 44) && entry.AlphaOffset < 0 &&
               entry.WidthPadding == 0 && entry.HeightPadding == 0 && (maxLod & 15) == 0 && entry.MipCount == maxLod / 16 + 1;
    }

    private static List<WiiGxCoverageMip>? ReadLevels(ReadOnlySpan<byte> data, NgcTexEntry entry)
    {
        var width = entry.Width;
        var height = entry.Height;
        var bytesLeft = entry.DataSize;
        var offset = entry.DataOffset;
        var levels = new List<WiiGxCoverageMip>(entry.MipCount);
        var tile = entry.FormatA == 14 ? 8 : 4;
        for (var level = 0; level < entry.MipCount; level++)
        {
            var size = ((width + tile - 1) / tile) * ((height + tile - 1) / tile) * 32;
            if (size > bytesLeft)
            {
                return null;
            }
            var source = data.Slice(offset, size);
            var pixels = entry.FormatA == 14
                ? NgcTexCmprDecoder.DecodeToRgba(source, width, height, useGxPalette: true)
                : NgcTexIa8Decoder.DecodeToRgba(source, width, height);
            NgcTexFile.FlipRows(pixels, width, height);
            levels.Add(new WiiGxCoverageMip(width, height, pixels));
            offset += size;
            bytesLeft -= size;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        return bytesLeft == 0 ? levels : null;
    }

    private static WiiGxIndirectTexture Bind(ModelDocument document, string? prefix, NgcWiiIndirectSampler sampler, SourceTexture source)
    {
        var role = sampler.Format == 14 ? "diffuse" : "offset";
        var name = $"{prefix}wii_tex_{source.Checksum:X8}_{sampler.TextureOrdinal}_{role}";
        var slot = ModelDocumentGeometryAdapter.AddTexture(document, name, source.Levels[0].GetPngBytes(), source.Checksum,
            distinguishChecksumVariantsByContent: true, distinguishChecksumVariantsByName: true);
        return new WiiGxIndirectTexture(slot, sampler, source.Levels);
    }

    private sealed record SourceTexture(uint Checksum, IReadOnlyList<WiiGxCoverageMip> Levels);
}
