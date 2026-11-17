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
    /// <param name="materials">Original materials in prepared occurrence order on success.</param>
    /// <param name="textures">Exact resolved raster per material, or null for an untextured slot.</param>
    /// <param name="token">Cancels each geometry, material and dictionary occurrence.</param>
    /// <returns>An explicit unsupported capability, or null. No output is published on refusal.</returns>
    internal static string? Check(ModelDocument document, RenderWareDffNativeSource source,
        out RwMaterial[] materials, out RwPs2NativeTexture?[] textures, CancellationToken token)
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
        var originals = new List<RwMaterial>();
        foreach (var geometry in source.Clump.Geometries)
        {
            token.ThrowIfCancellationRequested();
            if (geometry.SourceMorphTargetCount != 1 || geometry.Flags != 0x75 || geometry.Colors is not null ||
                geometry.Normals?.Length != geometry.Vertices.Length || geometry.UVs?.Length != geometry.Vertices.Length)
            {
                return "The PS2 skin program requires its complete lit, material-modulated, non-prelit source geometry.";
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
            originals.AddRange(geometry.Materials);
        }
        if (originals.Count != document.Materials.Count)
        {
            return "Changed PS2 skin material occurrences retain compatibility.";
        }
        var lookup = new Dictionary<string, RwPs2NativeTexture>(StringComparer.OrdinalIgnoreCase);
        foreach (var texture in source.NativeTextures)
        {
            token.ThrowIfCancellationRequested();
            if (!lookup.TryAdd(texture.Name, texture))
            {
                return "Duplicate PS2 source texture identities retain compatibility.";
            }
        }
        var resolved = new RwPs2NativeTexture?[originals.Count];
        for (var index = 0; index < originals.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var original = originals[index];
            var prepared = document.Materials[index];
            var factor = new Vector4(original.R, original.G, original.B, original.A) / 255f;
            if (original.NeversoftMaterial is not { } program || prepared.BaseColor != factor ||
                !original.Ambient.Equals(1f) || !original.Specular.Equals(1f) || !original.Diffuse.Equals(1f) ||
                original.GsAlpha != 0 || original.GsAlphaFix != 0 ||
                program.Header1 != 0 || program.Header2 != 0 || program.Header3 != 0 ||
                program.PassHeader0 != 1 || program.PassHeader1 != 1 ||
                program.PassHeader2 is not (0 or 0x18) || program.PassHeader3 > 1 ||
                program.Slot0.GsAlpha != 0 || program.Slot0.Color0 != Pack(original))
            {
                return "The complete PS2 skin slot-zero material program is outside the supported source profile.";
            }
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
            if (passTexture.Flags0 != 0 || passTexture.Flags1 != 0 || passTexture.AnimationFlags != 0 ||
                !string.Equals(passTexture.Name, original.TextureName, StringComparison.Ordinal) ||
                !string.IsNullOrEmpty(passTexture.MaskName) || !string.IsNullOrEmpty(original.MaskName) ||
                passTexture.Sampler != original.TextureSampler || passTexture.Plugin != original.NeversoftTexture ||
                !SupportedTextureWords(passTexture.Plugin) || !SupportedSampler(passTexture.Sampler))
            {
                return "Animated, masked or differing PS2 skin texture declarations retain compatibility.";
            }
            if (source.NativeTextureUnsupportedReason is { } textureReason)
            {
                return textureReason;
            }
            lookup.TryGetValue(passTexture.Name, out var raster);
            var dot = passTexture.Name.LastIndexOf('.');
            var alias = dot > 0 && lookup.TryGetValue(passTexture.Name[..dot], out var fallback) ? fallback : null;
            if (raster is not null && alias is not null && !ReferenceEquals(raster, alias))
            {
                return "Ambiguous PS2 texture suffix aliases retain compatibility.";
            }
            raster ??= alias;
            if (raster is null)
            {
                return "The PS2 skin raw source texture is unresolved.";
            }
            var dictionarySampler = new RwTextureSampler(raster.FilterAddressing);
            if (!SupportedSampler(dictionarySampler) || dictionarySampler.FilterMode != passTexture.Sampler.FilterMode ||
                dictionarySampler.AddressU != passTexture.Sampler.AddressU || dictionarySampler.AddressV != passTexture.Sampler.AddressV ||
                ((raster.Tex0 >> 34) & 7) != 1 || (raster.Tex1Low & 0x1C) != 0 ||
                raster.Width <= 0 || raster.Height <= 0 || raster.Pixels.Length != (long)raster.Width * raster.Height * 4 ||
                raster.ComponentEncoding is not (RwPs2TextureComponentEncoding.Rgba8 or RwPs2TextureComponentEncoding.Rgb5A1))
            {
                return "PS2 skin textures require matching level-zero sampling and RGBA modulation.";
            }
            // MXL=0 and equal min/mag filters make retained, uninterpreted K/L incapable of changing the sampled level/filter.
            resolved[index] = raster;
        }
        token.ThrowIfCancellationRequested();
        materials = originals.ToArray();
        textures = resolved;
        return null;
    }

    /// <summary>Accepts only the established repeat/clamp, non-mip filter profile; no modern sampler defaults are inferred.</summary>
    private static bool SupportedSampler(RwTextureSampler sampler) =>
        (sampler.RawWord & 0xFFFE0000) == 0 && sampler.FilterMode is 1 or 2 &&
        sampler.AddressU is 1 or 3 && sampler.AddressV is 1 or 3;

    /// <summary>Recognizes the retained ordinary texture declaration without assigning names to unknown fields.</summary>
    private static bool SupportedTextureWords(RwNeversoftTextureWords? words) => words is
    { Word0: 0x30303030, Word1: 0x30303030, Word2: 0x30303030, Word3: 0, Word4: 0, Word5: 0, Word6: 0 };

    /// <summary>Packs the four original bytes exactly as the automatic bridge's material RGBA source.</summary>
    private static uint Pack(RwMaterial material) =>
        material.R | (uint)material.G << 8 | (uint)material.B << 16 | (uint)material.A << 24;
}
