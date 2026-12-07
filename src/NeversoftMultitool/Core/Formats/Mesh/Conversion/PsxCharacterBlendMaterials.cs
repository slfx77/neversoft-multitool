// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture.Ps1;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps a PlayStation character's surfaces onto stock scene materials, drawing each blend equation exactly.</summary>
/// <remarks>
///     <para>
///         Face bit 0x40 makes a face semi-transparent and bits 0x180 select its ABR rate: 0 is half background plus half
///         face, 1 background plus face, 2 background minus face and 3 background plus a quarter of the face. On a
///         textured face only texels whose palette entry carries STP blend; the others draw solid and the key draws
///         nothing. An untextured face blends as a whole. The engine has no separate transparent pass; the stock scene
///         draws the blended groups after the solid ones.
///     </para>
///     <para>
///         The four rates are the four blend states the packet route sets (PsxV6StaticSceneRoute): rate 0 is a stock
///         Blend at one half, rates 1 and 3 an Additive at weight 1 and 1/4, and rate 2 a Subtractive at weight 1. The
///         scene opts these materials into display-encoded blending
///         (<see cref="PsxCharacterSceneAdapter.DisplayBlendMaterials" />), so each equation works on frame-buffer
///         values as the GPU's does.
///     </para>
///     <para>
///         Rate 0 draws the portable bake: an STP texel has alpha 128, an ordinary texel 255 and the key 0, and the
///         writer halves the corner alpha of an untextured face. The bake of rates 1 to 3 replaces the colour of STP
///         texels, so those rates draw the texture as the GPU reads it (<see cref="PsxMaterialBlend.RuntimeTexturePng" />),
///         whose decoder keeps STP and ordinary texels apart, and an untextured face draws the packet colour the writer
///         kept beside its white or black stand-in. A texture holding both kinds of texel is drawn twice from the same
///         corners: a mask keeps its ordinary texels, and a blended copy averages, adds or takes away its STP texels.
///     </para>
///     <para>
///         Every material, blended copies included, takes the figure's lighting: lit, or unlit where the game draws the
///         whole figure at its stored colours (<see cref="PsxCharacterSceneAdapter" />).
///     </para>
/// </remarks>
internal static class PsxCharacterBlendMaterials
{
    /// <summary>The mask cutoff between an STP texel's 128/255 and an ordinary texel's full alpha.</summary>
    private const float OrdinaryTexelCutoff = 0.75f;

    /// <summary>The material alpha that turns a baked STP texel's 128/255 into exactly one half.</summary>
    private const float HalfBlendAlpha = 255f / 256f;

    /// <summary>The portable rate-0 bake's alpha of an STP texel.</summary>
    private const byte BakedStpAlpha = 128;

    /// <summary>The portable rate-0 bake's alpha of an ordinary texel.</summary>
    private const byte BakedOrdinaryAlpha = 255;

    private const string MipLevelsReason =
        "A semi-transparent character texture with authored mip levels cannot be split by texel.";

    /// <summary>Which texels an image derived from a character texture keeps.</summary>
    private enum KeptTexels
    {
        /// <summary>The baked rate-0 STP texels at their own alpha; ordinary texels are cleared.</summary>
        BakedStp,

        /// <summary>The GPU texture's STP texels at full alpha; ordinary texels and the key are cleared.</summary>
        GpuStp,

        /// <summary>The GPU texture's ordinary texels at full alpha; STP texels and the key are cleared.</summary>
        GpuOrdinary
    }

    /// <summary>Creates the scene materials and, for textures holding both kinds of texel, their blended copies.</summary>
    /// <param name="document">One mesh whose primitives use the document's materials.</param>
    /// <param name="gains">The power-of-two packet gain of each document material.</param>
    /// <param name="unlit">Whether every material draws its stored colours without the scene's lights.</param>
    /// <param name="images">The scene images in document texture order; derived images are appended.</param>
    /// <param name="samplers">The scene samplers in the same order; a derived image's sampler is appended.</param>
    /// <param name="materials">The document's materials in order, then the blended copies.</param>
    /// <param name="blendedCopies">The appended blended copy of each split document material.</param>
    /// <param name="reason">Why a surface cannot be drawn as the engine draws it.</param>
    /// <param name="token">Cancels between materials and pixel batches.</param>
    /// <returns>Whether every surface was mapped.</returns>
    internal static bool TryCreate(ModelDocument document, IReadOnlyList<float> gains, bool unlit, List<SceneImage> images,
        List<SceneSampler> samplers, [NotNullWhen(true)] out List<SceneMaterial>? materials,
        [NotNullWhen(true)] out Dictionary<int, int>? blendedCopies, out string? reason, CancellationToken token)
    {
        materials = null;
        blendedCopies = null;
        reason = null;
        var meshSource = document.Meshes[0];
        var used = meshSource.Primitives.Select(static p => p.MaterialIndex).ToHashSet();
        var result = new List<SceneMaterial>(document.Materials.Count);
        var copies = new List<(int Source, SceneMaterial Material)>();
        var derived = new DerivedImages(document, images, samplers, token);
        for (var index = 0; index < document.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var surface = document.Materials[index];
            if (surface.NativeMetadata.Count != 0 || (surface.TextureIndex is { } bound && (uint)bound >= document.Textures.Count))
            {
                reason = "The character has an unresolved surface or native material effects.";
                return false;
            }
            var gain = gains[index];
            var color = surface.BaseColor * new Vector4(gain, gain, gain, 1);
            SceneTextureBinding? texture = surface.TextureIndex is { } t ? new SceneTextureBinding(t, t) : null;
            switch (surface.AlphaMode)
            {
                case ModelAlphaMode.Opaque:
                    result.Add(Material(surface, surface.Name, color, texture, SceneAlphaMode.Opaque, unlit));
                    continue;
                case ModelAlphaMode.Mask:
                    result.Add(Material(surface, surface.Name, color, texture, SceneAlphaMode.Mask, unlit));
                    continue;
                case ModelAlphaMode.Blend:
                    break;
                default:
                    throw new InvalidDataException("Unknown PSX character alpha mode.");
            }
            if (surface.PsxBlend is not { Rate: >= 0 and <= 3 } blend || color.W != 1)
            {
                reason = "This character's semi-transparent surface carries no PlayStation blend state.";
                return false;
            }
            var (mode, weight) = Equation(blend.Rate);
            if (surface.TextureIndex is not { } image)
            {
                if (blend.Rate == 0)
                {
                    // ApplyPsxUntexturedBlend halves an untextured face's corner alpha, so the whole polygon averages.
                    if (!CornerAlphaIs(meshSource, index, 0.5f, token))
                    {
                        reason = "An untextured semi-transparent character face does not carry the half-blend corner alpha.";
                        return false;
                    }
                    result.Add(Material(surface, surface.Name, color, null, SceneAlphaMode.Blend, unlit));
                    continue;
                }
                // The portable corner colour is a white or black stand-in; the corners draw their kept packet colour.
                if (!CarriesPacketColour(meshSource, index, blend.Rate, token))
                {
                    reason = "An untextured character face that adds or takes away its colour does not carry its packet colour.";
                    return false;
                }
                result.Add(Material(surface, surface.Name, color with { W = weight }, null, mode, unlit));
                continue;
            }

            // Rate 0 draws the portable bake; rates 1 to 3 draw the texture as the GPU reads it.
            var gpu = blend.Rate != 0;
            var texels = gpu ? blend.RuntimeTexturePng : document.Textures[image].PngBytes;
            var levels = gpu
                ? AlphaLevels(texels, Ps1TextureDecoder.RuntimeSemiTransparencyAlpha, Ps1TextureDecoder.RuntimeOpaqueAlpha, token)
                : AlphaLevels(texels, BakedStpAlpha, BakedOrdinaryAlpha, token);
            if (!CornerAlphaIs(meshSource, index, 1f, token) || levels is not { } found || texels is null)
            {
                reason = "This character's semi-transparent texels are not marked by their palette as its blend expects.";
                return false;
            }
            if (gpu && !SameSize(texels, document.Textures[image].PngBytes))
            {
                reason = "The texture the GPU reads for a semi-transparent character face differs in size from its image.";
                return false;
            }
            var blendColor = color with { W = weight };
            if (!found.Stp || !found.Ordinary)
            {
                // One draw. With no STP texel nothing blends: ordinary texels draw solid and the key draws nothing. With
                // no ordinary texel every drawn texel blends. Rate 0's bake already holds either kind alone.
                var kept = found.Stp ? KeptTexels.GpuStp : KeptTexels.GpuOrdinary;
                if ((gpu ? derived.Get(image, texels, kept) : image) is not { } single)
                {
                    reason = MipLevelsReason;
                    return false;
                }
                var binding = new SceneTextureBinding(single, single);
                result.Add(found.Stp
                    ? Material(surface, surface.Name, blendColor, binding, mode, unlit)
                    : Material(surface, surface.Name, color, binding, SceneAlphaMode.Mask, unlit));
                continue;
            }
            if ((gpu ? derived.Get(image, texels, KeptTexels.GpuOrdinary) : image) is not { } solid)
            {
                reason = MipLevelsReason;
                return false;
            }
            // The copy completes the surface at the STP texels, so a smoothed cutoff would open a seam onto the
            // background between the two; the GPU's texel decision is hard.
            result.Add(new SceneMaterial(surface.Name, color, new SceneTextureBinding(solid, solid), SceneAlphaMode.Mask,
                OrdinaryTexelCutoff, surface.DoubleSided, unlit) { MaskEdge = SceneMaskEdge.Exact });
            if (!used.Contains(index))
            {
                continue;
            }
            if (derived.Get(image, texels, gpu ? KeptTexels.GpuStp : KeptTexels.BakedStp) is not { } stp)
            {
                reason = MipLevelsReason;
                return false;
            }
            copies.Add((index, Material(surface, $"{surface.Name}__stp", blendColor, new SceneTextureBinding(stp, stp),
                mode, unlit)));
        }

        blendedCopies = new Dictionary<int, int>(copies.Count);
        foreach (var (source, material) in copies)
        {
            blendedCopies.Add(source, result.Count);
            result.Add(material);
        }
        materials = result;
        return true;
    }

    /// <summary>Whether a surface's corners draw the packet colour the writer kept rather than their portable colour.</summary>
    /// <param name="surface">A document material.</param>
    /// <returns>True for an untextured face group that adds or takes away its colour.</returns>
    internal static bool TakesPacketColour(RenderMaterial surface) =>
        surface is { AlphaMode: ModelAlphaMode.Blend, TextureIndex: null, PsxBlend.Rate: 1 or 2 or 3 };

    /// <summary>The scene colour of a corner that takes its packet colour.</summary>
    /// <param name="corner">A corner <see cref="TryCreate" /> found to carry its packet colour.</param>
    /// <returns>The packet's display RGB in linear light, as an opaque untextured face's colour is written, at alpha 1.</returns>
    internal static Vector4 PacketColour(ModelVertex corner) =>
        PsxGeometryHelpers.DisplayRgbToLinear(corner.PsxPacketColor!.Value with { W = 1f });

    /// <summary>The stock blend and material alpha that draw one ABR rate's STP texels or untextured face.</summary>
    /// <param name="rate">The ABR rate, 0 to 3.</param>
    /// <returns>
    ///     Rate 0 averages, with the alpha that halves a baked STP texel's 128/255; rates 1 and 3 add the face at weight 1
    ///     and 1/4; rate 2 takes the face away at weight 1.
    /// </returns>
    private static (SceneAlphaMode Mode, float Weight) Equation(int rate) => rate switch
    {
        0 => (SceneAlphaMode.Blend, HalfBlendAlpha),
        1 => (SceneAlphaMode.Additive, 1f),
        2 => (SceneAlphaMode.Subtractive, 1f),
        3 => (SceneAlphaMode.Additive, .25f),
        _ => throw new ArgumentOutOfRangeException(nameof(rate), rate, "A PlayStation ABR rate is 0 to 3.")
    };

    private static SceneMaterial Material(RenderMaterial surface, string name, Vector4 color, SceneTextureBinding? texture,
        SceneAlphaMode alpha, bool unlit) =>
        new(name, color, texture, alpha, surface.AlphaCutoff, surface.DoubleSided, unlit);

    private static bool CornerAlphaIs(ModelMesh mesh, int materialIndex, float alpha, CancellationToken token)
    {
        foreach (var part in mesh.Primitives)
        {
            if (part.MaterialIndex != materialIndex)
            {
                continue;
            }
            for (var i = 0; i < part.Vertices.Length; i++)
            {
                if ((i & 0x3fff) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                if (part.Vertices[i].Color.W != alpha)
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Whether every corner of a surface kept its untextured packet colour for this rate.</summary>
    /// <remarks>The skinned writer keeps it only where the face's own packet is known (AuthoredUntexturedBlendRate).</remarks>
    private static bool CarriesPacketColour(ModelMesh mesh, int materialIndex, int rate, CancellationToken token)
    {
        foreach (var part in mesh.Primitives)
        {
            if (part.MaterialIndex != materialIndex)
            {
                continue;
            }
            for (var i = 0; i < part.Vertices.Length; i++)
            {
                if ((i & 0x3fff) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }
                var corner = part.Vertices[i];
                if (corner.PsxUntexturedBlendRate != rate ||
                    corner.PsxPacketColor is not { X: >= 0f and <= 1f, Y: >= 0f and <= 1f, Z: >= 0f and <= 1f })
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Which of two alpha levels a texture holds besides the key; null when it holds any other level.</summary>
    private static (bool Stp, bool Ordinary)? AlphaLevels(byte[]? png, byte stpAlpha, byte ordinaryAlpha,
        CancellationToken token)
    {
        if (png is not { Length: > 0 })
        {
            return null;
        }
        using var stream = new MemoryStream(png, false);
        var pixels = ImageFrameDecoder.Decode(stream, 16 * 1024 * 1024, 16384, token).Pixels.Span;
        var stp = false;
        var ordinary = false;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if ((i & 0x3fff) == 3)
            {
                token.ThrowIfCancellationRequested();
            }
            var alpha = pixels[i];
            if (alpha == stpAlpha)
            {
                stp = true;
            }
            else if (alpha == ordinaryAlpha)
            {
                ordinary = true;
            }
            else if (alpha != 0)
            {
                return null;
            }
        }
        return (stp, ordinary);
    }

    private static bool SameSize(byte[] png, byte[]? other) =>
        other is not null && ModelDocumentGeometryAdapter.TryExtractPngDimensions(png) is { } size &&
        ModelDocumentGeometryAdapter.TryExtractPngDimensions(other) is { } otherSize &&
        size.Width == otherSize.Width && size.Height == otherSize.Height;

    /// <summary>Keeps one kind of texel at its drawn alpha and clears the alpha of every other texel; RGB is unchanged.</summary>
    private static byte[] Keep(byte[] png, KeptTexels kept, CancellationToken token) =>
        PngExporter.TransformRootRgba8(png, (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = kept switch
                {
                    KeptTexels.BakedStp => pixels[i] == BakedOrdinaryAlpha ? (byte)0 : pixels[i],
                    KeptTexels.GpuStp => pixels[i] == Ps1TextureDecoder.RuntimeSemiTransparencyAlpha ? byte.MaxValue : (byte)0,
                    _ => pixels[i] == Ps1TextureDecoder.RuntimeOpaqueAlpha ? byte.MaxValue : (byte)0
                };
            }
        }, token);

    /// <summary>The images derived from a character's textures, each appended once after the copied images.</summary>
    private sealed class DerivedImages(ModelDocument document, List<SceneImage> images, List<SceneSampler> samplers,
        CancellationToken token)
    {
        private readonly Dictionary<(int Image, KeptTexels Kept), int> _appended = new();

        /// <summary>The image that draws only the kept texels of one texture, appended with its sampler once.</summary>
        /// <param name="image">The document texture, which is also its copied image and sampler ordinal.</param>
        /// <param name="texels">The texture the texels are read from: the portable bake for rate 0, else the GPU's.</param>
        /// <param name="kept">The texels drawn.</param>
        /// <returns>The image and sampler ordinal, or null when the texture carries authored mip levels.</returns>
        internal int? Get(int image, byte[] texels, KeptTexels kept)
        {
            if (_appended.TryGetValue((image, kept), out var existing))
            {
                return existing;
            }
            if (document.Textures[image].AuthoredLowerMips is { Count: > 0 })
            {
                return null;
            }
            var appended = images.Count;
            var suffix = kept switch
            {
                KeptTexels.BakedStp => "__stp",
                KeptTexels.GpuStp => "__gpu_stp",
                _ => "__gpu_solid"
            };
            images.Add(new SceneImage(images[image].Name + suffix, Keep(texels, kept, token), images[image].ExtrasJson));
            samplers.Add(samplers[image]);
            _appended.Add((image, kept), appended);
            return appended;
        }
    }
}
