using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     PS2 material construction: GS blend/alpha-test classification shared by
///     the scene, geom, and worldzone writers.
/// </summary>
internal static class Ps2MaterialWriter
{
    internal static RenderMaterial CreateSceneMaterial(Ps2Material material, string prefix = "")
    {
        var result = new RenderMaterial
        {
            Name = prefix + (QbKey.QbKey.TryResolve(material.Checksum) ?? $"mat_{material.Checksum:X8}")
        };
        result.NativeMetadata.Add(new Ps2GsRenderMetadata(material.RegAlpha, null, null, null, null,
            material.ClampUMode | ((ulong)material.ClampVMode << 2), material.TextureChecksum,
            material.GroupChecksum, material.AlphaRef, "ps2_scene_material"));
        return result;
    }

    private static ModelTextureWrap Ps2ClampToWrap(uint mode)
    {
        return mode is 1 or 2 ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat;
    }

    /// <summary>Gives a material its picture and decides how its transparency is exported.</summary>
    /// <param name="document">The model the picture is added to.</param>
    /// <param name="renderMaterial">The material to fill.</param>
    /// <param name="material">The game's material.</param>
    /// <param name="textureProvider">Finds a picture by its checksum.</param>
    /// <param name="isLayer">Whether the material draws a layer that lies exactly on another one.</param>
    /// <param name="isFaded">Whether some corners of what the material draws are not solid themselves.</param>
    internal static void ApplyPs2Material(
        ModelDocument document,
        RenderMaterial renderMaterial,
        Ps2Material material,
        MeshChecksumTextureResolver? textureProvider,
        bool isLayer = false,
        bool isFaded = true)
    {
        byte[]? pngBytes = null;
        if (textureProvider != null && material.TextureChecksum != 0)
        {
            pngBytes = textureProvider(material.TextureChecksum);
            if (pngBytes != null)
            {
                renderMaterial.TextureIndex ??= ModelDocumentGeometryAdapter.AddTexture(
                    document,
                    ModelDocumentGeometryAdapter.ResolveQbName(material.TextureChecksum,
                        $"tex_{material.TextureChecksum:X8}"),
                    pngBytes,
                    material.TextureChecksum,
                    material.ClampU ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
                    material.ClampV ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
                    true);
            }
        }

        // AREF <= 1 is the GS default always-pass alpha test (ATE=1/AGEQUAL/AREF=1
        // kills only a == 0) — a pass-through the engine programs unconditionally,
        // NOT a cutout. Exporting it as MASK@1/128 forced every semi-transparent
        // overlay (stubble/hair cards) fully opaque — the THAW "corrupted textures"
        // regression introduced by 884d018. Only a deliberately programmed higher
        // AREF exports as a mask cutoff.
        //
        // The flag is about the order things are drawn in. Most layers that mix with the one below do not have it.
        var mixes = isLayer && !material.IsOpaqueBlend;
        if ((material.Flags & (uint)Ps2MaterialFlags.Transparent) == 0 && !mixes)
        {
            if (material.AlphaRef >= 2)
            {
                renderMaterial.AlphaMode = ModelAlphaMode.Mask;
                renderMaterial.AlphaCutoff = GsAlphaRefToCutoff(material.AlphaRef);
            }

            return;
        }

        if (material.IsOpaqueBlend)
        {
            // A non-default alpha reference explicitly requests a cutout. Otherwise,
            // infer cutout versus graduated transparency from the texture itself so
            // partially transparent details such as hair remain visible.
            if (material.AlphaRef >= 2)
            {
                renderMaterial.AlphaMode = ModelAlphaMode.Mask;
                renderMaterial.AlphaCutoff = GsAlphaRefToCutoff(material.AlphaRef);
                return;
            }

            if (pngBytes != null &&
                Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes) == "BLEND")
            {
                renderMaterial.AlphaMode = ModelAlphaMode.Blend;
                return;
            }

            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            return;
        }

        var fixedOpacity = material.FixedBlendOpacity;
        if (fixedOpacity is >= Ps2SceneRenderSemantics.FixBlendOpaqueThreshold / 128f)
        {
            return;
        }

        // Dest-alpha blend (C = Ad): glTF has no destination alpha. Opaque base
        // passes write A=128 so Ad resolves to 1.0 and the layer reduces to Cs —
        // export OPAQUE (or the real alpha test when one is programmed) instead
        // of BLEND, which disabled depth-write and z-fought (Crown envmap layer).
        var blendCSource = (int)((material.RegAlpha >> 4) & 0x3);
        if (blendCSource == 1)
        {
            if (material.AlphaRef >= 2)
            {
                renderMaterial.AlphaMode = ModelAlphaMode.Mask;
                renderMaterial.AlphaCutoff = GsAlphaRefToCutoff(material.AlphaRef);
            }

            return;
        }

        // Standard source-alpha blend whose texture is really a hard-edged
        // cutout (or that carries a real alpha test): de-escalate to MASK so
        // depth-write stays on — mirrors the geom path's classification.
        // An AREF of one or less (the always-pass default) is not a real test,
        // so graduated overlays remain blended when that default is used.
        // A layer writes no depth of its own, and as a cutout it would fight with the surface it lies on.
        if (!mixes && pngBytes != null &&
            Ps2GeomRenderSemantics.IsStandardSourceAlphaBlend((byte)(material.RegAlpha & 0xFF)))
        {
            var textureAlphaMode = Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes);
            if (material.AlphaRef >= 2 || textureAlphaMode == "MASK")
            {
                renderMaterial.AlphaMode = ModelAlphaMode.Mask;
                renderMaterial.AlphaCutoff = material.AlphaRef >= 2
                    ? GsAlphaRefToCutoff(material.AlphaRef)
                    : 0.5f;
                return;
            }

            // Nothing of it lets anything through, so it is solid: as a blended surface it would not hide what is behind it.
            if (textureAlphaMode == "OPAQUE" && !isFaded)
            {
                return;
            }
        }

        renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        if (fixedOpacity.HasValue)
        {
            renderMaterial.BaseColor = new Vector4(1f, 1f, 1f, fixedOpacity.Value);
        }
    }

    internal static void ApplyPs2GeomMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        Ps2GeomLeaf leaf,
        MeshChecksumTextureResolver? textureProvider,
        Ps2Tex0ChecksumResolver? tex0Resolver,
        Ps2TexaTextureResolver? texaTextureProvider = null,
        uint? textureChecksumOverride = null,
        bool useTextureAlphaMode = false,
        string? alphaModeOverride = null,
        string? textureNamePrefix = null)
    {
        var textureChecksum = textureChecksumOverride
                              ?? (leaf.TextureChecksum != 0
                                  ? leaf.TextureChecksum
                                  : tex0Resolver?.Invoke(leaf.DmaTex0, leaf.GroupChecksum) ?? 0);
        byte[]? pngBytes = null;
        if ((textureProvider != null || texaTextureProvider != null) && textureChecksum != 0)
        {
            pngBytes = texaTextureProvider?.Invoke(textureChecksum, leaf.DmaTexa)
                       ?? textureProvider?.Invoke(textureChecksum);
            if (pngBytes != null)
            {
                renderMaterial.TextureIndex ??= ModelDocumentGeometryAdapter.AddTexture(
                    document,
                    (textureNamePrefix ?? string.Empty)
                    + ModelDocumentGeometryAdapter.ResolveQbName(textureChecksum, $"tex_{textureChecksum:X8}"),
                    pngBytes,
                    textureChecksum,
                    Ps2ClampToWrap((uint)(leaf.DmaClamp1 & 0x3)),
                    Ps2ClampToWrap((uint)((leaf.DmaClamp1 >> 2) & 0x3)),
                    true,
                    distinguishChecksumVariantsByName: textureNamePrefix != null);
            }
        }

        var bimodalTextureMask = false;
        var alphaMode = alphaModeOverride
                        ?? ClassifyPs2GeomEffectiveAlphaMode(leaf, pngBytes, useTextureAlphaMode,
                            out bimodalTextureMask);
        if (alphaMode == "MASK")
        {
            // The worldzone writer pre-computes the mode and passes it as the
            // override, which skips classification here — re-derive the
            // bimodal flag so the cutoff rule below still sees it.
            if (alphaModeOverride != null)
            {
                // When the whole picture is no mask, the part of it that a placed model's surface shows is one.
                var wholeMode = ClassifyPs2GeomEffectiveAlphaMode(leaf, pngBytes, useTextureAlphaMode, out bimodalTextureMask);
                bimodalTextureMask |= wholeMode != "MASK";
            }

            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            // Guard: MASK can be reached via texture classification while the
            // GS test register only holds the engine's always-pass default —
            // a computed cutoff of 0 would make the material fully opaque.
            var cutoff =
                useTextureAlphaMode || !Ps2GeomRenderSemantics.UsesAlphaTestMask(leaf.DmaTest1)
                    ? 0.5f
                    : Ps2GeomRenderSemantics.ComputeAlphaMaskCutoff(leaf.DmaTest1);
            // A bimodal de-escalation's cutout lives in the TEXTURE, not the
            // register: the engine draws these as source-alpha BLEND, and its
            // always-pass AREF=1 computes 1/128 ≈ 0.008, which the α≈2 hole
            // texels pass — the z_ho chainlink rendered solid (B8). A
            // deliberately programmed threshold (AREF >= 2) stays authored.
            if (bimodalTextureMask &&
                !Ps2GeomRenderSemantics.HasDeliberateAlphaTestCutoff(leaf.DmaTest1))
            {
                cutoff = 0.5f;
            }

            renderMaterial.AlphaCutoff = cutoff;
            return;
        }

        if (alphaMode == "BLEND")
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
            ApplyPs2FixedBlendAlpha(renderMaterial, leaf.DmaAlpha1);
        }
    }

    internal static string ClassifyPs2GeomEffectiveAlphaMode(
        Ps2GeomLeaf leaf,
        byte[]? pngBytes,
        bool useTextureAlphaMode)
    {
        return ClassifyPs2GeomEffectiveAlphaMode(leaf, pngBytes, useTextureAlphaMode, out _);
    }

    internal static string ClassifyPs2GeomEffectiveAlphaMode(
        Ps2GeomLeaf leaf,
        byte[]? pngBytes,
        bool useTextureAlphaMode,
        out bool bimodalTextureMask)
    {
        bimodalTextureMask = false;
        if (useTextureAlphaMode && pngBytes != null)
        {
            // An upper layer that is not blended would fight the surface that it lies exactly on.
            return leaf.Pass > 0 ? "BLEND" : Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes);
        }

        if (Ps2GeomDestinationAlphaSynthesis.ShouldFallbackToSourceAlphaBlend(leaf))
        {
            return "BLEND";
        }

        var alphaMode = Ps2GeomRenderSemantics.ClassifyWorldzoneAlphaMode(leaf);
        var alphaBlend = (byte)(leaf.DmaAlpha1 & 0xFF);

        // Destination-alpha draw (C = Ad) whose mask pass synthesis did not
        // find: the reduce-to-Cs OPAQUE rule is right for floor/hull overlay
        // passes over opaque bases (Ad = 1), but graduated glow art — z_ms's
        // JowBGlow light cones (B11) — rendered as solid sheets. Fall back to
        // the texture's own source alpha for graduated art only.
        if (alphaMode == "OPAQUE" &&
            Ps2GeomRenderSemantics.UsesDestinationAlphaBlend(alphaBlend) &&
            pngBytes != null &&
            Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes) == "BLEND")
        {
            return "BLEND";
        }

        if (alphaMode == "BLEND" && Ps2GeomRenderSemantics.IsStandardSourceAlphaBlend(alphaBlend))
        {
            // A solid layer that lies exactly on another surface stays blended, as only that draws it after the other.
            if (leaf.Pass == 0 && Ps2GeomSourceAlphaIsOpaque(leaf, pngBytes))
            {
                return Ps2GeomRenderSemantics.UsesAlphaTestMask(leaf.DmaTest1)
                    ? "MASK"
                    : "OPAQUE";
            }

            // Bimodal cutout textures (crosses, fringes) render better as MASK:
            // hard edges are preserved and depth-write stays on. Grass that the
            // corners fade into the dirt is no cutout, and neither is a layer that
            // lies exactly on another surface, with which a cutout would fight.
            if (pngBytes != null && leaf.Pass == 0 &&
                !Array.Exists(leaf.Vertices, static vertex => vertex.A < 126) &&
                Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes) == "MASK")
            {
                bimodalTextureMask = true;
                return "MASK";
            }
        }

        return alphaMode;
    }

    private static bool Ps2GeomSourceAlphaIsOpaque(Ps2GeomLeaf leaf, byte[]? pngBytes)
    {
        if (pngBytes == null ||
            Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes) != "OPAQUE")
        {
            return false;
        }

        return leaf.Vertices.All(static vertex => vertex.IsStripRestart || vertex.A >= 128);
    }

    /// <summary>
    ///     Convert a GS alpha-test reference (raw GS byte, 128 = nominal 1.0) to a glTF
    ///     MASK cutoff. Exported PNG alpha is rescaled by 255/128, so the cutoff must be
    ///     rescaled the same way: AREF/128 clamped to 1.0.
    /// </summary>
    private static float GsAlphaRefToCutoff(int alphaRef)
    {
        return Math.Min(alphaRef / 128f, 1f);
    }

    private static void ApplyPs2FixedBlendAlpha(RenderMaterial renderMaterial, ulong alpha)
    {
        var alphaBlend = (byte)(alpha & 0xFF);
        var aField = alphaBlend & 0x03;
        var bField = (alphaBlend >> 2) & 0x03;
        var cField = (alphaBlend >> 4) & 0x03;
        var dField = (alphaBlend >> 6) & 0x03;
        if (aField != 0 || bField != 1 || cField != 2 || dField != 1)
        {
            return;
        }

        var opacity = Math.Clamp(((alpha >> 32) & 0xFF) / 128f, 0f, 1f);
        renderMaterial.BaseColor = renderMaterial.BaseColor with { W = opacity };
    }
}
