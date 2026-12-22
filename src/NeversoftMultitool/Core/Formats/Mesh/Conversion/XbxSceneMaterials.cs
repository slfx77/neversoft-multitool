// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class XbxSceneMaterials
{
    private const string OpaqueAlphaMode = "OPAQUE";
    // The standalone Bell terrain view starts with the Xbox renderer's 4:1 cap.
    private static readonly SceneSampler XenBellDiffuseSampler = new(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat,
        SceneTextureFilter.LinearMipmapLinear, SceneTextureFilter.Linear)
    {
        Anisotropy = new SceneTextureAnisotropy(4)
    };

    internal static void Apply(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix, bool windowsShop = false, Thps4PcOutfitOverlay.Variant? outfitTexture = null,
        XbxNativeSkinProfile skinProfile = XbxNativeSkinProfile.None, XbxPassLayers? layers = null)
    {
        if (material.PspGe is { } psp)
        {
            ApplyPspGeMaterial(document, renderMaterial, material, psp, textureProvider, textureNamePrefix);
            return;
        }

        if (material.NextGenPs3 is not null || material.NextGenXen is not null || material.P8Ps3Park is not null)
        {
            if (document.NativeSource is XbxSceneNativeSource { IsProvingGroundPs3Park: true } &&
                material.NextGenPs3?.ProvingGroundWater is { } water)
            {
                renderMaterial.ProvingGroundWater = new(material.Checksum, water, material.Ps3WaterReflection, textureProvider);
            }
            else if (document.NativeSource is XbxSceneNativeSource { IsProvingGroundPs3Park: false,
                Scene.NativeSkinProfile: XbxNativeSkinProfile.ProvingGroundPs3 })
            {
                renderMaterial.ProvingGroundSkinLayers = ProvingGroundPs3SkinLayers.From(material, textureProvider);
            }
            // Use the original shader's diffuse inputs. Coverage is applied only for a decoded shader state.
            var pass = material.Passes[0];
            renderMaterial.AuthoredDiffuseSampler = material.XenDiffuseLowerMips is not null
                ? XenBellDiffuseSampler : material.Ps3DiffuseSampling?.Sampler;
            if (pass.HasColor)
            {
                renderMaterial.BaseColor = new System.Numerics.Vector4(pass.Color, pass.ColorW);
            }

            if (pass.TextureChecksum != 0 && textureProvider?.Invoke(pass.TextureChecksum) is { Length: > 0 } png)
            {
                var platform = material.NextGenXen is null ? "ps3" : "xen";
                var textureIndex = ModelDocumentGeometryAdapter.AddTexture(document,
                    (textureNamePrefix ?? string.Empty) + $"{platform}_tex_{pass.TextureChecksum:X8}",
                    png, pass.TextureChecksum, ModelTextureWrap.Repeat, ModelTextureWrap.Repeat, true,
                    distinguishChecksumVariantsByName: textureNamePrefix != null);
                renderMaterial.TextureIndex = textureIndex;
                if ((material.Ps3DiffuseSampling?.LowerMips ?? material.XenDiffuseLowerMips) is { } levels)
                {
                    document.Textures[textureIndex].AuthoredLowerMips = levels;
                }
                NextGenSkinAlphaMetadata.Apply(document, renderMaterial, material);
                ProvingGroundXenBlendCoverage.Apply(document, renderMaterial, material);
                ProvingGroundXenWibble.Apply(document, renderMaterial, material);
            }

            if (document.NativeSource is (XbxSceneNativeSource { IsProvingGroundPs3Park: true } or
                XbxSceneNativeSource { IsProvingGroundXenBell: true }) &&
                renderMaterial.AlphaMode == ModelAlphaMode.Opaque && renderMaterial.BaseColor.W is < 0f or > 1f)
            {
                // The portable opaque surface writes alpha one. The native pass keeps its authored factor.
                renderMaterial.BaseColor = renderMaterial.BaseColor with { W = 1f };
            }

            return;
        }

        if (material.ThawXenV3 is { } xen)
        {
            renderMaterial.DoubleSided = !material.SingleSided;
            RegisterPass0Texture(
                document,
                renderMaterial,
                material,
                textureProvider,
                textureNamePrefix);
            var isPark = document.NativeSource is XbxSceneNativeSource { IsThawXenPark: true };
            if (renderMaterial.TextureIndex.HasValue && (isPark || skinProfile == XbxNativeSkinProfile.ThawXen))
            {
                ApplyThawXenBaseAlpha(renderMaterial, xen, isPark);
            }
            return;
        }

        var (textureAlphaMode, bakeApplied) =
            RegisterPass0Texture(document, renderMaterial, material, textureProvider, textureNamePrefix, windowsShop, outfitTexture,
                layers?.Separates(material.Checksum) == true);

        // Pass-0 blend mode — not the texture's alpha histogram — decides
        // framebuffer blending: the engine alpha-BLENDS hair/overlay cards
        // (vBLEND_MODE_ADD..BLEND_FIXED = 1..6, DrawOrder-sorted, with
        // AlphaCutoff usually 1 just to kill a==0 texels). Classifying those
        // bimodal textures as MASK@cutoff-1/255 rendered every fringe texel
        // fully opaque WITH depth-write → hair-card z-fighting (billyjoe,
        // boone). Sorted alone never forces BLEND. A baked ADD/SUBTRACT texture
        // (modes 1-4) always framebuffer-blends, even when the SOURCE image was
        // opaque — the bake moved the blend strength into its alpha channel.
        var firstBlendMode = material.Passes.Length > 0 ? material.Passes[0].BlendMode : 0;
        var framebufferBlends = firstBlendMode is >= 1 and <= 6;
        // Corners that fade a solid picture let through what is behind it all the same.
        if (framebufferBlends && (textureAlphaMode != OpaqueAlphaMode || bakeApplied || layers?.Fades(material.Checksum) == true))
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (!(material.HasNoAlphaTest && firstBlendMode == 0) &&
                 (textureAlphaMode == "MASK" ||
                  (material.AlphaCutoff >= 1 && textureAlphaMode != OpaqueAlphaMode)))
        {
            // Opaque framebuffer write + D3D alpha test (ALPHAREF 0-255, GEQUAL).
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = material.AlphaCutoff >= 1
                ? material.AlphaCutoff / 255f
                : 0.5f;
        }
    }

    private static void ApplyThawXenBaseAlpha(RenderMaterial material, ThawXenV3MaterialInfo source, bool isPark)
    {
        if (source.SourcePasses is not [{ SourceIndex: 0, IsColorPass: true } first, ..])
        {
            return;
        }
        // The base blend mode matches Windows on the two qualified parks and on all 231
        // mode-5 draws in the paired retail skins. Auxiliary passes carry separate blend words.
        var blend = first.RawBlendWord & 0xFFFF;
        var cutoff = source.RawCutoffByte;
        if (blend == 5)
        {
            material.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (isPark && blend == 0 && cutoff > 8 && (cutoff & 1) == 0)
        {
            // Portable Windows-equivalent cutoff. Above 8, all 356 paired values
            // equal twice the Windows byte. Xbox byte 8 maps to several thresholds.
            material.AlphaMode = ModelAlphaMode.Mask;
            material.AlphaCutoff = (cutoff / 2) / 255f;
        }
    }

    private static void ApplyPspGeMaterial(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        PspGeMaterialInfo state,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix)
    {
        renderMaterial.DoubleSided = state.CullEnable != 1 || state.CullMode is not (0 or 1);
        // A GE alpha-test reference does nothing while command 0x22 disables
        // the test. Do not let an image histogram or Xbox pass defaults turn
        // these authored opaque draws into MASK/BLEND materials.
        if (state is { AlphaBlendEnable: 1, Blend: 0x32 })
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Blend;
        }
        else if (state is { AlphaBlendEnable: 0, AlphaTestEnable: 1 }
                                             && PspGeMaterialRenderMetadata.IsPortableAlphaTest(state.AlphaTest))
        {
            renderMaterial.AlphaMode = ModelAlphaMode.Mask;
            renderMaterial.AlphaCutoff = ((state.AlphaTest!.Value >> 8) & 0xFF) / 255f;
        }

        var textureChecksum = material.Passes.Length > 0 ? material.Passes[0].TextureChecksum : (uint?)null;
        var metadata = new PspGeMaterialRenderMetadata(material.Checksum, textureChecksum, state);
        if (textureChecksum is > 0 && textureProvider?.Invoke(textureChecksum.Value) is { Length: > 0 } png)
        {
            // Raw embedded pixels: no Xbox overlay compositor, framebuffer
            // blend bake, alpha scaling, or RGB-double texture modification.
            var textureIndex = ModelDocumentGeometryAdapter.AddTexture(
                document,
                (textureNamePrefix ?? string.Empty) + $"psp_tex_{textureChecksum.Value:X8}",
                png,
                textureChecksum,
                (state.TextureWrap.GetValueOrDefault() & 1) != 0
                    ? ModelTextureWrap.ClampToEdge
                    : ModelTextureWrap.Repeat,
                (state.TextureWrap.GetValueOrDefault() & 0x100) != 0
                    ? ModelTextureWrap.ClampToEdge
                    : ModelTextureWrap.Repeat,
                true,
                distinguishChecksumVariantsByName: textureNamePrefix != null);
            metadata = metadata with
            {
                BaseTextureDecoded = true
            };
            if (state is { TextureEnable: 1, MapMode: { } mapMode } && (mapMode & 3) == 0
                && !metadata.TextureFunctionUnapplied)
            {
                renderMaterial.TextureIndex = textureIndex;
                metadata = metadata with
                {
                    BaseTextureBound = true
                };
            }
        }

        // Standalone writer callers need the same metadata as MeshModelParser.
        var metadataIndex = renderMaterial.NativeMetadata.FindIndex(static item => item is PspGeMaterialRenderMetadata);
        if (metadataIndex < 0)
        {
            renderMaterial.NativeMetadata.Add(metadata);
        }
        else
        {
            renderMaterial.NativeMetadata[metadataIndex] = metadata;
        }
    }

    /// <summary>
    ///     Resolves, bakes, and registers the material's document texture.
    ///     Returns the RAW pass-0 image's alpha classification (so the caller's
    ///     Blend/MASK decisions stay byte-identical to the pre-bake behaviour)
    ///     and whether a pass-0 ADD/SUBTRACT framebuffer bake was applied.
    /// </summary>
    private static (string TextureAlphaMode, bool BakeApplied) RegisterPass0Texture(
        ModelDocument document,
        RenderMaterial renderMaterial,
        XbxMaterial material,
        MeshChecksumTextureResolver? textureProvider,
        string? textureNamePrefix, bool windowsShop = false, Thps4PcOutfitOverlay.Variant? outfitTexture = null, bool firstPassOnly = false)
    {
        if (textureProvider == null || material.Passes.Length == 0)
        {
            return (OpaqueAlphaMode, false);
        }

        var pass = material.Passes[0];
        if (pass.TextureChecksum == 0)
        {
            return (OpaqueAlphaMode, false);
        }

        var pngBytes = textureProvider(pass.TextureChecksum);
        if (pngBytes == null)
        {
            return (OpaqueAlphaMode, false);
        }

        // The v3 reader gets its material state from the original record. Its
        // base image can be shared by many park materials without decoding it again to inspect alpha.
        var textureAlphaMode = material.ThawXenV3 is null
            ? Ps2GeomDestinationAlphaSynthesis.ClassifyTextureAlphaMode(pngBytes)
            : OpaqueAlphaMode;

        // Bake what glTF cannot express: composite pass-k overlays (in-shader
        // ADD/SUB/LERP layers — tattoos, detail maps) onto the pass-0 image,
        // then convert a pass-0 ADD/SUBTRACT framebuffer blend into the
        // portable alpha approximation.
        var finalPng = pngBytes;
        var composited = 0;
        if (outfitTexture is not null)
        {
            finalPng = outfitTexture.Png;
            composited = outfitTexture.CompositedCount;
        }
        else if (!windowsShop && !firstPassOnly && material.Passes.Length > 1 && material.ThawXenV3 == null)
        {
            (finalPng, composited) = XbxPassCompositor.CompositeOverlays(material, finalPng, textureProvider);
        }

        var bakeApplied = material.ThawXenV3 == null
                          && XbxPassCompositor.IsFramebufferBakeMode(pass.BlendMode);
        var variant = composited > 0 || bakeApplied;
        if (material.ThawXenV3 == null && XbxPassCompositor.HasFixedAlpha(pass))
        {
            if (textureAlphaMode != OpaqueAlphaMode)
            {
                finalPng = MeshTextureHelper.MakeSolid(finalPng, material.AlphaCutoff);
                variant = true;
            }

            if (pass.BlendMode == 6 && pass.FixedAlpha < 128)
            {
                renderMaterial.BaseColor = renderMaterial.BaseColor with { W = XbxPassCompositor.FixedAlphaScale(pass.FixedAlpha) };
                renderMaterial.AlphaMode = ModelAlphaMode.Blend;
            }
        }

        if (bakeApplied)
        {
            finalPng = XbxPassCompositor.ApplyFramebufferBlendBake(finalPng, pass.BlendMode, pass.FixedAlpha);
            MarkBakedRecipe(renderMaterial, pass.BlendMode is 1 or 2 ? "additive" : "subtractive");
        }

        // Baked variants register under a synthetic checksum + name suffix so a
        // plain material sharing the same source texture keeps the pristine
        // copy (the PSX per-ABR-rate precedent).
        var checksum = variant
            ? XbxPassCompositor.CreateSyntheticTextureChecksum(material)
            : pass.TextureChecksum;
        var name = (textureNamePrefix ?? string.Empty) +
                   ModelDocumentGeometryAdapter.ResolveQbName(pass.TextureChecksum,
                       $"tex_{pass.TextureChecksum:X8}") +
                   XbxPassCompositor.TextureNameSuffix(pass.BlendMode, composited);
        renderMaterial.TextureIndex ??= ModelDocumentGeometryAdapter.AddTexture(
            document,
            name,
            finalPng,
            checksum,
            pass.UAddressing == XbxPass.Clamp ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
            pass.VAddressing == XbxPass.Clamp ? ModelTextureWrap.ClampToEdge : ModelTextureWrap.Repeat,
            true,
            distinguishChecksumVariantsByName: textureNamePrefix != null);

        return (textureAlphaMode, bakeApplied);
    }

    /// <summary>
    ///     Records the baked shader recipe on the material's
    ///     <see cref="XbxMaterialRenderMetadata" /> so the Blender importer's
    ///     xbx_material branch can pick the matching Eevee recipe.
    /// </summary>
    private static void MarkBakedRecipe(RenderMaterial renderMaterial, string recipe)
    {
        for (var i = 0; i < renderMaterial.NativeMetadata.Count; i++)
        {
            if (renderMaterial.NativeMetadata[i] is XbxMaterialRenderMetadata xbxMeta)
            {
                renderMaterial.NativeMetadata[i] = xbxMeta with
                {
                    BakedRecipe = recipe
                };
            }
        }
    }
}
