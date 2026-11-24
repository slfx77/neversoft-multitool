using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Qualifies the intrinsic ordinary PS2 skin slot-zero program, separately from viewer illumination.</summary>
internal static class DffPs2SkinMaterialAdmission
{
    /// <summary>Matches every prepared material occurrence to complete original declarations and raw level-zero pixels.</summary>
    /// <param name="document">Stable original parser/writer snapshot.</param>
    /// <param name="source">Its retained DFF and independently decoded GS dictionary.</param>
    /// <param name="materials">Original materials and owning geometry indices in prepared occurrence order.</param>
    /// <param name="textures">Exact resolved raster per material, or null for an untextured slot.</param>
    /// <param name="token">Cancels each geometry, material and dictionary occurrence.</param>
    /// <returns>An explicit unsupported capability, or null. No output is published on refusal.</returns>
    internal static string? Check(ModelDocument document, RenderWareDffNativeSource source,
        out (RwMaterial Material, int Geometry)[] materials, out RwPs2NativeTexture?[] textures, CancellationToken token)
    {
        materials = [];
        textures = [];
        if (source.Clump.SourceLibraryId != 0x310)
        {
            return "The PS2 skin program requires its observed original library declaration.";
        }
        if (source.Clump.NativePreviewUnsupportedReason is { } sourceReason)
        {
            return sourceReason;
        }
        var originals = new List<(RwMaterial Material, int Geometry)>();
        for (var geometryIndex = 0; geometryIndex < source.Clump.Geometries.Length; geometryIndex++)
        {
            token.ThrowIfCancellationRequested();
            var geometry = source.Clump.Geometries[geometryIndex];
            var colorStreamMatches = geometry.Flags switch
            {
                0x75 => geometry.Colors is null,
                0x7D => geometry.Colors?.Length == geometry.Vertices.Length,
                _ => false
            };
            if (geometry.SourceMorphTargetCount != 1 || !colorStreamMatches ||
                geometry.Normals?.Length != geometry.Vertices.Length || geometry.UVs?.Length != geometry.Vertices.Length)
            {
                return "The PS2 skin program requires complete lit, material-modulated geometry and its declared vertex colors.";
            }
            foreach (var normal in geometry.Normals!)
            {
                token.ThrowIfCancellationRequested();
                if (!float.IsFinite(normal.X) || !float.IsFinite(normal.Y) || !float.IsFinite(normal.Z) ||
                    normal == Vector3.Zero || !float.IsFinite(normal.LengthSquared()))
                {
                    return "Unresolved original PS2 skin normals retain compatibility.";
                }
            }
            if (geometry.SourceBinMesh is { } stream)
            {
                foreach (var batch in stream.Meshes)
                {
                    foreach (var vertex in batch.Indices)
                    {
                        token.ThrowIfCancellationRequested();
                        if ((uint)vertex > ushort.MaxValue)
                        {
                            return "The original PS2 BinMesh consumer requires unchanged sixteen-bit source indices.";
                        }
                    }
                }
            }
            foreach (var material in geometry.Materials) originals.Add((material, geometryIndex));
        }
        if (originals.Count != document.Materials.Count)
        {
            return "Changed PS2 skin material occurrences retain compatibility.";
        }
        var defaultLookup = new DffPs2SkinTextureLookup(source.NativeTextures, source.NativeTextureUnsupportedReason, null, token);
        if (defaultLookup.DuplicateNames) return "Duplicate PS2 source texture identities retain compatibility.";
        var outfitLookups = new Dictionary<RwGeometryTextures, DffPs2SkinTextureLookup>(ReferenceEqualityComparer.Instance);
        var resolved = new RwPs2NativeTexture?[originals.Count];
        for (var index = 0; index < originals.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var (original, geometryIndex) = originals[index];
            if (source.Clump.IsMaskedOut(source.Clump.Geometries[geometryIndex])) continue;
            var prepared = document.Materials[index];
            var outfit = source.GeometryTextures?[geometryIndex];
            var factor = outfit?.ColorOverride(original) ?? new Vector4(original.R, original.G, original.B, original.A) / 255f;
            if (original.NeversoftMaterial is not { } program || prepared.BaseColor != factor ||
                !original.Ambient.Equals(1f) || !original.Specular.Equals(1f) || !original.Diffuse.Equals(1f) ||
                program.Header1 != 0 || program.Header2 != 0 || program.Header3 != 0 ||
                program.PassHeader0 != 1 || program.PassHeader1 != 1 ||
                original.GsAlpha != unchecked((byte)program.Slot0.GsAlpha) ||
                original.GsAlphaFix != unchecked((byte)(program.Slot0.GsAlpha >> 32)))
            {
                return "The complete PS2 skin slot-zero material program is outside the supported source profile.";
            }
            var alpha = program.Slot0.GsAlpha;
            // 25B428 takes the skin vertex packet color from the modulated RW material.
            // The slot-zero hook sets ALPHA and TEST afterwards. The officer's belt supplies
            // 128 in the material and 127 in the pass, including on its source-over draw.
            if (outfit is null && program.Slot0.Color0 != Pack(original))
                return "The complete PS2 skin slot-zero material program is outside the supported source profile.";
            var decal = outfit is not null && original.A == 255 && program.Slot0.Texture is not null &&
                DffPs2SkinBlend.IsSourceOver(alpha) && program.PassHeader2 is 0 or 0x08 or 0x18 &&
                program.PassHeader3 is 0 or 0x14;
            // FIX comes from ALPHA independently of the decoded raster's palette size.
            // The shader still tests the fragment alpha before applying FIX.
            var fixedOver = outfit is not null && original.A == 255 && program.Slot0.Texture is not null &&
                DffPs2SkinBlend.IsFixedOver(alpha);
            var opaque = alpha == 0 || outfit is not null && DffPs2SkinBlend.IsSourceColor(alpha);
            // The shoe and aviator frame both use 0x14 to opt out of the HSV callback
            // (1119AC). Slot-zero texturing still follows each material's texture declaration.
            var opaqueUntintedPass = outfit is not null && original.A == 255 && alpha == 0 &&
                program is { PassHeader2: 0, PassHeader3: 0x14 };
            var supportedFlags = program.PassHeader2 is 0 or 0x18 || fixedOver && program.PassHeader2 == 8;
            if (!decal && !opaqueUntintedPass && ((!opaque && !fixedOver) || !supportedFlags || program.PassHeader3 > 1))
                return "The complete PS2 skin slot-zero material program is outside the supported source profile.";
            // The established automatic skin bridge invokes slot zero. A second serialized slot is not another draw.
            if (program.Slot0.Texture is not { } passTexture)
            {
                if (!string.IsNullOrEmpty(original.TextureName) || original.TextureSampler is not null ||
                    original.NeversoftTexture is not null || prepared.TextureIndex is not null)
                {
                    return "The PS2 skin slot-zero texture declaration differs from its ordinary material.";
                }
                continue;
            }
            if (passTexture.Flags0 != 0 || passTexture.Flags1 != 0 || !UsesSkinUvs(passTexture, outfit is not null) ||
                !string.Equals(passTexture.Name, original.TextureName, StringComparison.Ordinal) ||
                !string.IsNullOrEmpty(passTexture.MaskName) || !string.IsNullOrEmpty(original.MaskName) ||
                passTexture.Sampler != original.TextureSampler || passTexture.Plugin != original.NeversoftTexture ||
                !SupportedTextureWords(passTexture.Plugin, outfit is not null) ||
                !SupportedSampler(passTexture.Sampler, outfit is not null))
            {
                return "Animated, masked or differing PS2 skin texture declarations retain compatibility.";
            }
            var lookup = defaultLookup;
            if (outfit is not null)
            {
                if (!outfitLookups.TryGetValue(outfit, out lookup))
                {
                    var (originalTextures, reason) = outfit.Original.Decode(token);
                    lookup = new DffPs2SkinTextureLookup(originalTextures, reason, outfit.Replacements, token);
                    outfitLookups.Add(outfit, lookup);
                }
            }
            var lookupReason = lookup.Resolve(passTexture.Name, token, out var raster);
            if (lookupReason is not null || raster is null)
                return lookupReason ?? "The PS2 skin raw source texture is unresolved.";
            if (decal && !SupportsSourceOver(raster, token))
                return "The PS2 skater source-alpha pass requires a supported indexed palette within GS alpha 0..128.";
            var dictionarySampler = new RwTextureSampler(raster.FilterAddressing);
            // A named lookup retains the existing outfit dictionary object (242118/241DE0).
            // Its new reference count bypasses all three stream sampler setters at 23FC30..23FC54.
            var standaloneMismatch = outfit is null && (dictionarySampler.FilterMode != passTexture.Sampler.FilterMode ||
                dictionarySampler.AddressU != passTexture.Sampler.AddressU || dictionarySampler.AddressV != passTexture.Sampler.AddressV);
            if (!SupportedSampler(dictionarySampler, false) || standaloneMismatch ||
                ((raster.Tex0 >> 34) & 7) != 1 || (raster.Tex1Low & 0x1C) != 0 ||
                raster.Width <= 0 || raster.Height <= 0 || raster.Pixels.Length != (long)raster.Width * raster.Height * 4 ||
                raster.ComponentEncoding is not (RwPs2TextureComponentEncoding.Rgba8 or RwPs2TextureComponentEncoding.Rgb5A1))
            {
                return "PS2 skin textures require supported level-zero dictionary sampling and RGBA modulation.";
            }
            // MXL=0 and equal min/mag filters make retained, uninterpreted K/L incapable of changing the sampled level/filter.
            resolved[index] = raster;
        }
        token.ThrowIfCancellationRequested();
        materials = originals.ToArray();
        textures = resolved;
        return null;
    }

    private static bool SupportsSourceOver(RwPs2NativeTexture raster, CancellationToken token)
    {
        if (raster.ComponentEncoding == RwPs2TextureComponentEncoding.Rgb5A1)
            return (raster.Depth, raster.RasterFormat) is (4, 0x4104) or (8, 0x2104);
        if (raster.ComponentEncoding != RwPs2TextureComponentEncoding.Rgba8 ||
            (raster.Depth, raster.RasterFormat) is not ((4, 0x4504) or (8, 0x2504)))
            return false;
        // RGBA palettes already contain GS-domain alpha. Values above 128 require extrapolation
        // that DX12's normalized source-alpha blend cannot represent.
        var pixels = raster.Pixels.Span;
        for (var offset = 3; offset < pixels.Length; offset += 4)
        {
            token.ThrowIfCancellationRequested();
            if (pixels[offset] > 128) return false;
        }
        return true;
    }

    /// <summary>Accepts only the established repeat/clamp, non-mip filter profile; no modern sampler defaults are inferred.</summary>
    private static bool SupportedSampler(RwTextureSampler sampler, bool outfit) =>
        (sampler.RawWord & 0xFFFE0000) == 0 && (sampler.FilterMode is 1 or 2 ||
            outfit && sampler.FilterMode == 6 && !sampler.RequestsGeneratedMipmaps) &&
        sampler.AddressU is 1 or 3 && sampler.AddressV is 1 or 3;

    /// <summary>Recognizes the retained ordinary texture declaration without assigning names to unknown fields.</summary>
    private static bool SupportedTextureWords(RwNeversoftTextureWords? words, bool outfit) => words is
        { Word0: 0x30303030, Word1: 0x30303030, Word2: 0x30303030, Word4: 0, Word5: 0, Word6: 0 } &&
        // 129E28 writes the default 12-character string and its terminator, then zeros the three words at +16.
        (words.Word3 == 0 || outfit && (words.Word3 & 0xff) == 0);

    private static bool UsesSkinUvs(RwNeversoftPassTexture texture, bool outfit) =>
        texture.AnimationFlags == 0 ||
        // Retail cargo shorts set material bit 0x20 (129AC8). Its UV updater 271D98 is called by the sector
        // and generic material nodes; the skin's 28F3A0 instances original UVs and calls 25AE00 directly.
        outfit && texture.AnimationFlags == 1 && texture.Parameters0 == Vector4.One &&
        texture.Parameters1 == new Vector4(25, 0, 1, 1);

    /// <summary>Packs the four original bytes exactly as the automatic bridge's material RGBA source.</summary>
    private static uint Pack(RwMaterial material) =>
        material.R | (uint)material.G << 8 | (uint)material.B << 16 | (uint)material.A << 24;
}
