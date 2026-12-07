// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps a PlayStation character's surfaces onto stock scene materials, drawing the half blend exactly.</summary>
/// <remarks>
///     <para>
///         Face bit 0x40 makes a face semi-transparent and bits 0x180 select its ABR rate: 0 is half background plus half
///         face, 1 background plus face, 2 background minus face and 3 background plus a quarter of the face. On a
///         textured face only texels whose palette entry carries STP blend; the others draw solid and the key draws
///         nothing. An untextured face blends as a whole. The engine has no separate transparent pass; the stock scene
///         draws the blended groups after the solid ones.
///     </para>
///     <para>
///         Rate 0 is drawn by display-encoded blending: the portable bake gives an STP texel alpha 128, an ordinary texel
///         255 and the key 0, and the writer halves the corner alpha of an untextured face. A texture holding both kinds
///         of texel is drawn twice from the same corners: a mask keeps its ordinary texels, and a blended copy whose
///         ordinary texels are cleared adds its STP texels. Rates 1 to 3 are refused rather than approximated, since the
///         stock scene adds only in linear light and has no subtractive blend.
///     </para>
/// </remarks>
internal static class PsxCharacterBlendMaterials
{
    /// <summary>The mask cutoff between an STP texel's 128/255 and an ordinary texel's full alpha.</summary>
    private const float OrdinaryTexelCutoff = 0.75f;

    /// <summary>The material alpha that turns a baked STP texel's 128/255 into exactly one half.</summary>
    private const float HalfBlendAlpha = 255f / 256f;

    /// <summary>Creates the scene materials and, for textures holding both kinds of texel, their blended copies.</summary>
    /// <param name="document">One mesh whose primitives use the document's materials.</param>
    /// <param name="gains">The power-of-two packet gain of each document material.</param>
    /// <param name="images">The scene images in document texture order; a blended copy's image is appended.</param>
    /// <param name="samplers">The scene samplers in the same order; a blended copy's sampler is appended.</param>
    /// <param name="materials">The document's materials in order, then the blended copies.</param>
    /// <param name="blendedCopies">The appended blended copy of each split document material.</param>
    /// <param name="reason">Why a surface cannot be drawn as the engine draws it.</param>
    /// <param name="token">Cancels between materials and pixel batches.</param>
    /// <returns>Whether every surface was mapped.</returns>
    internal static bool TryCreate(ModelDocument document, IReadOnlyList<float> gains, List<SceneImage> images,
        List<SceneSampler> samplers, [NotNullWhen(true)] out List<SceneMaterial>? materials,
        [NotNullWhen(true)] out Dictionary<int, int>? blendedCopies, out string? reason, CancellationToken token)
    {
        materials = null;
        blendedCopies = null;
        reason = null;
        var otherRates = document.Materials
            .Where(static m => m.AlphaMode == ModelAlphaMode.Blend && m.PsxBlend is { Rate: not 0 })
            .Select(static m => m.PsxBlend!.Rate).Distinct().Order().ToArray();
        if (otherRates.Length != 0)
        {
            reason = "Character inspection draws the PlayStation half-background, half-face blend; this character also blends by " +
                     string.Join(" and ", otherRates.Select(RateName)) +
                     ", which the stock scene cannot draw exactly: it adds only in linear light and has no subtractive blend.";
            return false;
        }

        var meshSource = document.Meshes[0];
        var used = meshSource.Primitives.Select(static p => p.MaterialIndex).ToHashSet();
        var result = new List<SceneMaterial>(document.Materials.Count);
        var copies = new List<(int Source, SceneMaterial Material)>();
        var blendedImages = new Dictionary<int, int>();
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
                    result.Add(Material(surface, surface.Name, color, texture, SceneAlphaMode.Opaque, surface.AlphaCutoff));
                    continue;
                case ModelAlphaMode.Mask:
                    result.Add(Material(surface, surface.Name, color, texture, SceneAlphaMode.Mask, surface.AlphaCutoff));
                    continue;
                case ModelAlphaMode.Blend:
                    break;
                default:
                    throw new InvalidDataException("Unknown PSX character alpha mode.");
            }
            if (surface.PsxBlend is null || color.W != 1)
            {
                reason = "This character's semi-transparent surface carries no PlayStation blend state.";
                return false;
            }
            if (surface.TextureIndex is not { } image)
            {
                // ApplyPsxUntexturedBlend halves an untextured face's corner alpha, so the whole polygon averages.
                if (!CornerAlphaIs(meshSource, index, 0.5f, token))
                {
                    reason = "An untextured semi-transparent character face does not carry the half-blend corner alpha.";
                    return false;
                }
                result.Add(Material(surface, surface.Name, color, null, SceneAlphaMode.Blend, surface.AlphaCutoff));
                continue;
            }
            if (!CornerAlphaIs(meshSource, index, 1f, token) || BakedAlphaLevels(document.Textures[image], token) is not { } levels)
            {
                reason = "This character's semi-transparent texels are not marked by their palette as the half blend expects.";
                return false;
            }
            if (!levels.Stp)
            {
                // No texel carries STP, so nothing blends: ordinary texels draw solid and the key draws nothing.
                result.Add(Material(surface, surface.Name, color, texture, SceneAlphaMode.Mask, surface.AlphaCutoff));
                continue;
            }
            var half = color with { W = HalfBlendAlpha };
            if (!levels.Ordinary)
            {
                result.Add(Material(surface, surface.Name, half, texture, SceneAlphaMode.Blend, surface.AlphaCutoff));
                continue;
            }
            // The copy completes the surface at the STP texels, so a smoothed cutoff would open a seam onto the
            // background between the two; the GPU's texel decision is hard.
            result.Add(new SceneMaterial(surface.Name, color, texture, SceneAlphaMode.Mask, OrdinaryTexelCutoff,
                surface.DoubleSided, unlit: false) { MaskEdge = SceneMaskEdge.Exact });
            if (!used.Contains(index))
            {
                continue;
            }
            if (!blendedImages.TryGetValue(image, out var blendedImage))
            {
                if (document.Textures[image].AuthoredLowerMips is { Count: > 0 })
                {
                    reason = "A semi-transparent character texture with authored mip levels cannot be split by texel.";
                    return false;
                }
                blendedImage = images.Count;
                images.Add(new SceneImage($"{images[image].Name}__stp",
                    BlendedTexelsOnly(document.Textures[image].PngBytes!, token), images[image].ExtrasJson));
                samplers.Add(samplers[image]);
                blendedImages.Add(image, blendedImage);
            }
            copies.Add((index, Material(surface, $"{surface.Name}__stp", half,
                new SceneTextureBinding(blendedImage, blendedImage), SceneAlphaMode.Blend, surface.AlphaCutoff)));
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

    private static SceneMaterial Material(RenderMaterial surface, string name, Vector4 color, SceneTextureBinding? texture,
        SceneAlphaMode alpha, float cutoff) =>
        new(name, color, texture, alpha, cutoff, surface.DoubleSided, unlit: false);

    private static string RateName(int rate) => rate switch
    {
        1 => "ABR 1 (background plus face)",
        2 => "ABR 2 (background minus face)",
        3 => "ABR 3 (background plus a quarter of the face)",
        _ => $"ABR {rate}"
    };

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

    /// <summary>Which baked rate-0 alpha levels a texture holds; null when it holds any other level.</summary>
    private static (bool Stp, bool Ordinary)? BakedAlphaLevels(ModelTexture texture, CancellationToken token)
    {
        if (texture.PngBytes is not { Length: > 0 } png)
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
            switch (pixels[i])
            {
                case 0:
                    break;
                case 128:
                    stp = true;
                    break;
                case 255:
                    ordinary = true;
                    break;
                default:
                    return null;
            }
        }
        return (stp, ordinary);
    }

    /// <summary>Clears the ordinary texels of a baked rate-0 texture, leaving its STP texels and key as they are.</summary>
    private static byte[] BlendedTexelsOnly(byte[] png, CancellationToken token) =>
        PngExporter.TransformRootRgba8(png, static (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] == 255)
                {
                    pixels[i] = 0;
                }
            }
        }, token);
}
