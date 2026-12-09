// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Texture.Ps1;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The PS1 semi-transparency state of one face group, with its texture as the GPU reads it.</summary>
/// <param name="Rate">
///     The ABR equation: 0 is half back plus half front, 1 is back plus front, 2 is back minus front and
///     3 is back plus a quarter front.
/// </param>
/// <param name="RuntimeTexturePng">
///     The decoded texture whose alpha still marks each CLUT entry's STP bit, or null for an untextured group.
/// </param>
internal sealed record PsxMaterialBlend(int Rate, byte[]? RuntimeTexturePng);

/// <summary>Carries PS1 semi-transparent face groups into the packet scene as the GPU draws them.</summary>
/// <remarks>
///     The portable document bakes each ABR equation into texture alpha because glTF has one blend mode. The packet
///     scene instead keeps the equation and the texture with its STP marks: a marked texel blends, an ordinary texel
///     is drawn solid and the zero CLUT key is not drawn. Shared sees these surfaces as cutouts drawn after the solid
///     ones, farthest first; the application route owns the blend state.
/// </remarks>
internal static class PsxPacketBlend
{
    /// <summary>Names the ABR equation in a scene material's extras.</summary>
    internal const string RateKey = "neversoftPsxBlendRate";

    /// <summary>Keeps every texel but the zero CLUT key.</summary>
    internal const float CoverageCutoff = 1f / 255f;

    private const int DrawPriority = 1;
    private const int MaximumTextureBytes = 4 * 1024 * 1024;
    private const int MaximumTexturePixels = 1024 * 1024;
    private const int MaximumTextureEdge = 1024;

    /// <summary>Explains why a document's semi-transparent groups cannot be drawn by the packet route.</summary>
    /// <param name="source">The emitted document.</param>
    /// <param name="token">Cancels texture inspection.</param>
    /// <returns>A reason, or null when every group keeps what the PS1 GPU needs.</returns>
    internal static string? SourceReason(ModelDocument source, CancellationToken token)
    {
        var checkedTextures = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var material in source.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.PsxBlend is not { } blend)
            {
                continue;
            }

            if (blend.Rate is < 0 or > 3 || material.AlphaMode != ModelAlphaMode.Blend)
            {
                return "A PS1 semi-transparent surface declares an unknown blend equation.";
            }

            if ((material.TextureIndex is null) != (blend.RuntimeTexturePng is null))
            {
                return "A PS1 semi-transparent surface lost its texture as the GPU reads it.";
            }

            if (blend.RuntimeTexturePng is { } png && checkedTextures.Add(png) && !HasOnlyRuntimeTexels(png, token))
            {
                return "A PS1 semi-transparent texture has no per-texel STP marks.";
            }
        }

        return null;
    }

    /// <summary>Marks the textures bound by a surface that is not semi-transparent.</summary>
    /// <param name="source">The emitted document.</param>
    /// <returns>One flag per texture, in the document's order.</returns>
    internal static bool[] SolidTextureUse(ModelDocument source)
    {
        var used = new bool[source.Textures.Count];
        foreach (var material in source.Materials)
        {
            if (material.PsxBlend is null && material.TextureIndex is { } texture && (uint)texture < (uint)used.Length)
            {
                used[texture] = true;
            }
        }

        return used;
    }

    /// <summary>Adds each semi-transparent group's GPU texture after the copied portable images.</summary>
    /// <param name="source">The emitted document after <see cref="SourceReason" /> passed.</param>
    /// <param name="images">The copied images; runtime textures are appended.</param>
    /// <param name="samplers">The copied samplers; one nearest sampler is appended per runtime texture.</param>
    /// <param name="token">Cancels between materials.</param>
    /// <returns>The appended image and sampler ordinal for each textured semi-transparent material ordinal.</returns>
    internal static Dictionary<int, int> AppendRuntimeImages(ModelDocument source, List<SceneImage> images,
        List<SceneSampler> samplers, CancellationToken token)
    {
        var bindings = new Dictionary<int, int>();
        var appended = new Dictionary<(byte[] Png, int Texture), int>(RuntimeImageComparer.Instance);
        for (var index = 0; index < source.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var material = source.Materials[index];
            if (material.PsxBlend is not { RuntimeTexturePng: { } png } || material.TextureIndex is not { } texture)
            {
                continue;
            }

            if (!appended.TryGetValue((png, texture), out var image))
            {
                image = images.Count;
                var portable = source.Textures[texture];
                var copied = samplers[texture];
                images.Add(new SceneImage(portable.Name + "__gpu", png, images[texture].ExtrasJson));
                samplers.Add(new SceneSampler(copied.WrapU, copied.WrapV, SceneTextureFilter.Nearest,
                    SceneTextureFilter.Nearest));
                appended.Add((png, texture), image);
            }

            bindings.Add(index, image);
        }

        return bindings;
    }

    /// <summary>Declares one semi-transparent group to Shared and to the packet route.</summary>
    /// <param name="material">The emitted surface.</param>
    /// <param name="blend">Its ABR equation.</param>
    /// <param name="image">The appended runtime image and sampler ordinal, or null when untextured.</param>
    /// <param name="sourceJson">The surface's source-index extras.</param>
    /// <returns>A cutout or solid surface drawn after the ordinary ones, farthest first.</returns>
    internal static SceneMaterial CreateMaterial(RenderMaterial material, PsxMaterialBlend blend, int? image,
        string sourceJson)
    {
        var extras = JsonNode.Parse(sourceJson)!.AsObject();
        extras[RateKey] = blend.Rate;
        return new SceneMaterial(material.Name, material.BaseColor,
            image is { } ordinal ? new SceneTextureBinding(ordinal, ordinal) : null,
            image is null ? SceneAlphaMode.Opaque : SceneAlphaMode.Mask, CoverageCutoff, material.DoubleSided,
            material.Unlit, SceneJson.Serialize(extras))
        {
            RenderState = new SceneRenderState(drawOrder: new SceneDrawOrder(DrawPriority, SceneDrawSort.BackToFront))
        };
    }

    /// <summary>
    ///     Copies a semi-transparent group for a sky layer: the same equation and texture without the world's
    ///     farthest-first order, since the sky draws before the world in its own order (<see cref="PsxSceneSky" />).
    /// </summary>
    /// <param name="declared">A surface <see cref="CreateMaterial" /> wrote.</param>
    /// <returns>The background copy.</returns>
    internal static SceneMaterial CreateBackgroundMaterial(SceneMaterial declared) =>
        new(declared.Name, declared.BaseColor, declared.Texture, declared.AlphaMode, declared.AlphaCutoff,
            declared.DoubleSided, declared.Unlit, declared.ExtrasJson);

    /// <summary>Whether a scene material is a semi-transparent group's background copy.</summary>
    /// <param name="material">A material of the immutable packet scene.</param>
    /// <returns>True for <see cref="CreateBackgroundMaterial" />'s shape.</returns>
    internal static bool IsBackgroundDeclared(SceneMaterial material) =>
        TryReadRate(material, out _) && material.RenderState is null &&
        material.AlphaMode == (material.Texture is null ? SceneAlphaMode.Opaque : SceneAlphaMode.Mask) &&
        material.AlphaCutoff == CoverageCutoff;

    /// <summary>Reads a scene material's ABR equation.</summary>
    /// <param name="material">A material of an admitted packet scene.</param>
    /// <param name="rate">The equation from zero to three.</param>
    /// <returns>True for a semi-transparent group.</returns>
    internal static bool TryReadRate(SceneMaterial material, out int rate)
    {
        rate = -1;
        if (material.ExtrasJson is not { } json)
        {
            return false;
        }

        using var extras = JsonDocument.Parse(json);
        return extras.RootElement.ValueKind == JsonValueKind.Object &&
               extras.RootElement.TryGetProperty(RateKey, out var value) &&
               value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out rate) && rate is >= 0 and <= 3;
    }

    /// <summary>
    ///     Checks that a scene material is exactly the declaration <see cref="CreateMaterial" /> writes, or its
    ///     background copy (<see cref="CreateBackgroundMaterial" />), which only sky nodes may use.
    /// </summary>
    /// <param name="material">A material of the immutable packet scene.</param>
    /// <returns>True for a complete semi-transparent declaration.</returns>
    internal static bool IsDeclared(SceneMaterial material)
    {
        if (IsBackgroundDeclared(material))
        {
            return true;
        }
        return TryReadRate(material, out _) &&
               material.RenderState is
               {
                   DrawOrder: { Priority: DrawPriority, Sort: SceneDrawSort.BackToFront }, Blend: null,
                   AlphaTest: null, Depth: null, Stencil: null, Cull: null, FrontFace: null, VertexColorUse: null,
                   ViewAngleOpacity: null, ViewDepthOffset: null, BackFaceLighting: null
               } &&
               material.AlphaMode == (material.Texture is null ? SceneAlphaMode.Opaque : SceneAlphaMode.Mask) &&
               material.AlphaCutoff == CoverageCutoff;
    }

    /// <summary>Reads each material's PS1 blend equation.</summary>
    /// <param name="scene">The validated packet scene.</param>
    /// <returns>One equation or minus one per material, or null when no surface is semi-transparent.</returns>
    internal static int[]? ReadRates(SharedModelDocument scene)
    {
        int[]? rates = null;
        for (var index = 0; index < scene.Materials.Count; index++)
        {
            if (!TryReadRate(scene.Materials[index], out var rate))
            {
                continue;
            }

            if (rates is null)
            {
                rates = new int[scene.Materials.Count];
                Array.Fill(rates, -1);
            }

            rates[index] = rate;
        }

        return rates;
    }

    /// <summary>Tells whether a packet scene needs blending in display space.</summary>
    /// <param name="scene">An admitted packet scene.</param>
    /// <returns>True when at least one material is a semi-transparent group.</returns>
    internal static bool HasBlend(SharedModelDocument scene)
    {
        foreach (var material in scene.Materials)
        {
            if (TryReadRate(material, out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks that every texel is the zero key, an ordinary CLUT entry or an STP entry.</summary>
    /// <param name="png">The decoder's runtime texture.</param>
    /// <param name="token">Cancels decoding.</param>
    /// <returns>True when the alpha channel holds only the decoder's three runtime values.</returns>
    internal static bool HasOnlyRuntimeTexels(byte[] png, CancellationToken token)
    {
        if (png.Length is < 33 or > MaximumTextureBytes)
        {
            return false;
        }

        try
        {
            using var input = new MemoryStream(png, false);
            var pixels = ImageFrameDecoder.Decode(input, MaximumTexturePixels, MaximumTextureEdge, token).Pixels.Span;
            for (var offset = 3; offset < pixels.Length; offset += 4)
            {
                if (pixels[offset] is not (0 or Ps1TextureDecoder.RuntimeOpaqueAlpha
                    or Ps1TextureDecoder.RuntimeSemiTransparencyAlpha))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or
                                          EndOfStreamException or OverflowException or ArgumentException)
        {
            return false;
        }
    }

    private sealed class RuntimeImageComparer : IEqualityComparer<(byte[] Png, int Texture)>
    {
        internal static readonly RuntimeImageComparer Instance = new();

        public bool Equals((byte[] Png, int Texture) left, (byte[] Png, int Texture) right)
        {
            return ReferenceEquals(left.Png, right.Png) && left.Texture == right.Texture;
        }

        public int GetHashCode((byte[] Png, int Texture) value)
        {
            return HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value.Png),
                value.Texture);
        }
    }
}
