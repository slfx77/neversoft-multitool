// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves GX texture ordinals within their original bank and material directory.</summary>
internal sealed class NgcSceneTextureBank(
    IReadOnlyList<Ps2Texture> textures,
    Dictionary<uint, NgcSeparateRgba8Image>? separateImages,
    NgcWiiMaterialBindings? bindings,
    HashSet<NgcWiiOverlay>? qualifiedOverlays,
    NgcWiiFourLayerTextureBank? fourLayerTextures,
    NgcWiiIndirectTextureBank? indirectTextures)
{
    private readonly Dictionary<(uint Ordinal, int Channel), IReadOnlyList<WiiGxCoverageMip>> _projections = [];

    internal static NgcSceneTextureBank? TryOpen(byte[] data, NgcWiiMaterialBindings? bindings = null)
    {
        Dictionary<uint, NgcSeparateRgba8Image>? separateImages = bindings is null ? null : [];
        var source = NgcTexFile.Parse(data, separateImages, bindings?.SeparateTextureOrdinals.ToHashSet());
        return source.Success
            ? new NgcSceneTextureBank(source.Textures, separateImages, bindings, ReadOverlayEntries(data, bindings),
                NgcWiiFourLayerTextureBank.Read(data, bindings, source.Textures, separateImages),
                NgcWiiIndirectTextureBank.Read(data, bindings))
            : null;
    }

    internal bool ContainsTexture(uint ordinal) => GetTexture(ordinal)?.Pixels is not null;

    internal byte[]? ResolveTexture(uint ordinal) => GetTexture(ordinal) is { Pixels: { } pixels } texture
        ? ImageWriter.WritePngToMemory(texture.Width, texture.Height, pixels) : null;

    internal bool TryApplyMaterial(ModelDocument document, RenderMaterial material, ConsoleScene scene,
        int materialIndex, string? texturePrefix)
    {
        if (bindings is null)
        {
            return false;
        }

        var source = scene.Materials[materialIndex];
        if (bindings.Indirect.TryGetValue(materialIndex, out var indirect))
        {
            return indirectTextures?.TryApply(document, material, scene, source.Checksum, indirect, texturePrefix) == true;
        }
        if (bindings.FourLayers.TryGetValue(materialIndex, out var fourLayer))
        {
            return fourLayerTextures?.TryApply(document, material, scene, source, fourLayer, textures, texturePrefix) == true;
        }
        if (bindings.Overlays.TryGetValue(materialIndex, out var overlay))
        {
            return TryApplyOverlay(document, material, scene, source, overlay, texturePrefix);
        }
        return bindings.Coverage.TryGetValue(materialIndex, out var coverage) &&
               TryApplyCoverage(document, material, source, coverage, texturePrefix);
    }

    private bool TryApplyCoverage(ModelDocument document, RenderMaterial material, XbxMaterial source,
        NgcWiiSeparateAlpha binding, string? texturePrefix)
    {
        if (source.Passes is not [{ } pass] || binding.TextureOrdinal != pass.TextureChecksum ||
            GetTexture(binding.TextureOrdinal) is not { } texture ||
            Project(binding.TextureOrdinal, texture, binding.Channel) is not { } levels)
        {
            return false;
        }
        var wrap = binding.Clamp ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
        var channel = binding.Channel == 1 ? "green" : "blue";
        var name = $"{texturePrefix}wii_tex_{texture.Checksum:X8}_{binding.TextureOrdinal}_coverage_{channel}";
        material.TextureIndex = ModelDocumentGeometryAdapter.AddTexture(document, name, levels[0].GetPngBytes(), texture.Checksum,
            wrap, wrap, distinguishChecksumVariantsByContent: true, distinguishChecksumVariantsByName: true);
        material.AlphaMode = binding.Blend ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque;
        material.AlphaCutoff = binding.Cutoff / 255f;
        // The texture upload sets maximum LOD from the actual bound source chain.
        material.NativeMetadata.Add(new NgcWiiCoverageRenderMetadata(binding with { MaxMip = levels.Count - 1 }, levels));
        return true;
    }

    private bool TryApplyOverlay(ModelDocument document, RenderMaterial material, ConsoleScene scene,
        XbxMaterial source, NgcWiiOverlay binding, string? texturePrefix)
    {
        if (source.Passes is not [{ } basePass, { } overlayPass] || basePass.TextureChecksum != binding.BaseOrdinal ||
            overlayPass.TextureChecksum != binding.OverlayOrdinal || qualifiedOverlays?.Contains(binding) != true ||
            GetTexture(binding.BaseOrdinal) is not { Pixels: { } color } baseTexture ||
            baseTexture.Width != binding.BaseWidth || baseTexture.Height != binding.BaseHeight ||
            GetTexture(binding.OverlayOrdinal) is not { Pixels: { } overlayPixels } overlayTexture ||
            overlayTexture.Width != binding.OverlayWidth || overlayTexture.Height != binding.OverlayHeight ||
            scene.Sectors.SelectMany(sector => sector.Meshes).Any(mesh => mesh.MaterialChecksum == source.Checksum &&
                !HasCompleteOverlayCoordinates(mesh)))
        {
            return false;
        }

        byte[] overlayPng;
        var overlaySuffix = "overlay_native_alpha";
        if (binding.UsesSeparateOverlayAlpha)
        {
            if (Project(binding.OverlayOrdinal, overlayTexture, 1) is not [{ } layer])
            {
                return false;
            }

            overlayPng = layer.GetPngBytes();
            overlaySuffix = "overlay_green";
        }
        else
        {
            overlayPng = ImageWriter.WritePngToMemory(overlayTexture.Width, overlayTexture.Height, overlayPixels);
        }

        var baseName = $"{texturePrefix}wii_tex_{baseTexture.Checksum:X8}_{binding.BaseOrdinal}_base";
        material.TextureIndex = ModelDocumentGeometryAdapter.AddTexture(document, baseName,
            ImageWriter.WritePngToMemory(baseTexture.Width, baseTexture.Height, color), baseTexture.Checksum,
            distinguishChecksumVariantsByContent: true, distinguishChecksumVariantsByName: true);
        var overlayName = $"{texturePrefix}wii_tex_{overlayTexture.Checksum:X8}_{binding.OverlayOrdinal}_{overlaySuffix}";
        var layerIndex = ModelDocumentGeometryAdapter.AddTexture(document, overlayName, overlayPng,
            overlayTexture.Checksum, distinguishChecksumVariantsByContent: true, distinguishChecksumVariantsByName: true);
        material.AlphaMode = ModelAlphaMode.Opaque;
        material.NativeMetadata.Add(new NgcWiiOverlayRenderMetadata(layerIndex));
        return true;
    }

    private static bool HasCompleteOverlayCoordinates(XbxMesh mesh) =>
        mesh.ExtraTexCoords is [var uv1, ..] && uv1.Length == mesh.Vertices.Length &&
        Array.TrueForAll(mesh.Vertices, static vertex => vertex.HasColor) &&
        Array.TrueForAll(uv1, static uv => float.IsFinite(uv.X) && float.IsFinite(uv.Y));

    private IReadOnlyList<WiiGxCoverageMip>? Project(uint ordinal, Ps2Texture texture, int channel)
    {
        if (separateImages is null || !separateImages.TryGetValue(ordinal, out var side) ||
            !ReferenceEquals(side.Levels[0].Color, texture.Pixels))
        {
            return null;
        }

        var key = (ordinal, channel);
        if (!_projections.TryGetValue(key, out var levels))
        {
            levels = side.Levels.Select(level => WiiGxCoverageMip.Project(level, channel)).ToArray();
            _projections.Add(key, levels);
        }
        return levels;
    }

    private static HashSet<NgcWiiOverlay>? ReadOverlayEntries(ReadOnlySpan<byte> data, NgcWiiMaterialBindings? bindings)
    {
        if (bindings is not { Overlays.Count: > 0 } || !NgcTexFile.TryReadHeader(data, out var header, out _))
        {
            return null;
        }
        var qualified = new HashSet<NgcWiiOverlay>();
        foreach (var binding in bindings.Overlays.Values)
        {
            if (!TryReadOverlayEntry(data, header, binding.BaseOrdinal, out var baseEntry))
            {
                continue;
            }

            // The side chain's range was checked when loading the bank. The native-alpha overlay
            // samples its own alpha, while this program reads the base's separate alpha only into the discarded result.
            if (binding.UsesSeparateOverlayAlpha || (baseEntry.AlphaOffset >= 0 &&
                TryReadOverlayEntry(data, header, binding.OverlayOrdinal, out var overlayEntry) &&
                overlayEntry.AlphaOffset < 0))
            {
                qualified.Add(binding);
            }
        }
        return qualified;
    }

    private static bool TryReadOverlayEntry(ReadOnlySpan<byte> data, NgcTexHeader header, uint ordinal,
        out NgcTexEntry entry)
    {
        if (ordinal == 0 || ordinal > header.TextureCount)
        {
            entry = default;
            return false;
        }

        return NgcTexFile.TryReadEntry(data, header, (int)ordinal - 1, out entry, out _) &&
               entry is { FormatA: 6, FormatB: 12, MipCount: 1 };
    }

    private Ps2Texture? GetTexture(uint ordinal) => ordinal > 0 && ordinal <= textures.Count
        ? textures[(int)ordinal - 1] : null;
}

internal sealed record NgcWiiCoverageRenderMetadata(NgcWiiSeparateAlpha Source, IReadOnlyList<WiiGxCoverageMip> MipLevels)
    : NativeRenderMetadata("wii_gx_coverage")
{
    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["textureOrdinal"] = Source.TextureOrdinal,
        ["channel"] = Source.Channel == 1 ? "green" : "blue",
        ["vertexAlpha"] = Source.MultiplyVertexAlpha,
        ["alphaReference"] = (int)Source.Cutoff,
        ["blend"] = Source.Blend,
        ["depthWrite"] = Source.DepthWrite,
        ["cullFront"] = Source.CullFront,
        ["mipBias"] = Source.MipBias,
        ["maxMip"] = Source.MaxMip
    };
}
