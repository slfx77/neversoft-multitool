using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal enum RwBspColorEquation { SourceColor, SourceOver, AddFixed, SubtractFixed }

/// <summary>Slot-zero WORLD draw state in original material-index order. A refusal retains its material and raster.</summary>
internal sealed record RwBspMaterialProgram(int MaterialIndex, RwMaterial Material)
{
    internal RwBspDrawMaterial? Queue { get; private init; }
    internal RwBspColorEquation? Rgb { get; private init; }
    internal byte Fixed { get; private init; }
    internal RwPs2NativeTexture? Raster { get; private init; }
    internal RwTextureSampler? Sampler { get; private init; }
    internal RwBspUvMotion? Uv { get; private init; }
    internal int? TextureCoordinateSet { get; private init; }
    internal string? UnsupportedReason { get; private init; }
    internal int MaximumMipLevel => Raster is null ? 0 : (int)((Raster.Tex1Low >> 2) & 7);

    /// <summary>PS2 TEST from the installed slot-zero hook: alpha greater than zero, KEEP on failure.</summary>
    internal static bool PassesAlphaTest(byte fragmentAlpha) => fragmentAlpha != 0;

    /// <summary>Computes the source GS ALPHA equation on one clamped 8-bit output channel.</summary>
    internal byte BlendChannel(byte source, byte destination, byte fragmentAlpha)
    {
        var value = Rgb switch
        {
            RwBspColorEquation.SourceColor => source,
            RwBspColorEquation.SourceOver => destination + (((source - destination) * fragmentAlpha) >> 7),
            RwBspColorEquation.AddFixed => destination + ((source * Fixed) >> 7),
            RwBspColorEquation.SubtractFixed => destination + ((-source * Fixed) >> 7),
            _ => throw new InvalidOperationException(UnsupportedReason ?? "Unknown WORLD ALPHA equation.")
        };
        return (byte)Math.Clamp(value, 0, 255);
    }

    internal static IReadOnlyList<RwBspMaterialProgram> Prepare(RenderWareBspNativeSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (rasters, dictionaryReason) = source.TextureDictionary?.Decode(token)
            ?? (Array.Empty<RwPs2NativeTexture>(), "The original WORLD texture dictionary is missing.");
        var names = rasters.ToLookup(texture => texture.Name, StringComparer.OrdinalIgnoreCase);
        var materials = source.World.Materials;
        var normalPipelineMaterials = FindNormalPipelineMaterials(source.World, token);
        var programs = new RwBspMaterialProgram[materials.Length];
        for (var index = 0; index < programs.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            programs[index] = Read(index, materials[index], names, dictionaryReason, normalPipelineMaterials.Contains(index));
        }
        return Array.AsReadOnly(programs);
    }

    private static HashSet<int> FindNormalPipelineMaterials(RwBspWorld world, CancellationToken token)
    {
        var normal = new HashSet<int>();
        var overridden = new HashSet<int>();
        foreach (var sector in world.Sections)
        {
            token.ThrowIfCancellationRequested();
            if (sector.SourceBinMesh is not { } mesh || sector.MatListWindowBase != 0)
                return [];
            var destination = sector.UsesDefaultMaterialPipeline ? normal : overridden;
            foreach (var batch in mesh.Meshes)
            {
                if (batch.Indices.Count != 0)
                    destination.Add(batch.MaterialIndex);
            }
        }
        normal.ExceptWith(overridden);
        return normal;
    }

    private static RwBspMaterialProgram Read(int index, RwMaterial material, ILookup<string, RwPs2NativeTexture> rasters,
        string? dictionaryReason, bool usesNormalSectorPipeline)
    {
        var result = new RwBspMaterialProgram(index, material);
        if (material.NeversoftMaterial is not { } declarations)
            return result with { UnsupportedReason = "Missing complete WORLD AF01 material program." };

        // 25B9DC and 25BACC submit pass zero on the textured and untextured paths respectively.
        var slot = declarations.Slot0;
        var texture = slot.Texture;
        var matches = texture is null ? [] : rasters[texture.Name].Take(2).ToArray();
        var raster = matches.Length == 1 ? matches[0] : null;
        result = result with
        {
            Queue = new RwBspDrawMaterial(index, unchecked((ushort)declarations.Header0), declarations.PassHeader2),
            Rgb = Decode(slot.GsAlpha), Fixed = unchecked((byte)(slot.GsAlpha >> 32)),
            Raster = raster, Sampler = raster is null ? null : new RwTextureSampler(raster.FilterAddressing),
            Uv = RwBspUvMotion.Read(texture),
            // The normal PS2ManagerWorldSector pipeline binds XYZ, UV0 and RGBA only (123700..123754).
            // Its UV instancer (26D92C..26D9DC) reads sector UV0 even when AF01 slot-zero Flags0 is 1.
            TextureCoordinateSet = texture is { Flags0: 0, Flags1: 0 } ||
                (texture is { Flags0: 1, Flags1: 0, AnimationFlags: 0 } && usesNormalSectorPipeline) ? 0 : null
        };

        if (declarations is not { Header1: 0, Header2: 0, Header3: 0, PassHeader0: 1, PassHeader1: 1,
                Slot1: { Texture: null, GsAlpha: 0 } } || (declarations.PassHeader2 & ~0x1A) != 0)
            return result with { UnsupportedReason = "Unresolved WORLD material header or additional slot." };
        if (result.Rgb is null)
            return result with { UnsupportedReason = $"Unresolved WORLD GS ALPHA 0x{slot.GsAlpha:X}." };
        if (!float.IsFinite(material.Ambient) || !float.IsFinite(material.Specular) || !float.IsFinite(material.Diffuse))
            return result with { UnsupportedReason = "Non-finite WORLD material surface coefficients." };
        if (texture is null)
            return material.BspTextureFlag == 0 && string.IsNullOrEmpty(material.TextureName) ? result :
                result with { UnsupportedReason = "WORLD slot-zero and ordinary texture declarations differ." };
        if (material.BspTextureFlag != 1 || !string.Equals(texture.Name, material.TextureName, StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(texture.MaskName) || !string.IsNullOrEmpty(material.MaskName) ||
            texture.Sampler != material.TextureSampler || texture.Plugin != material.NeversoftTexture)
            return result with { UnsupportedReason = "WORLD slot-zero and ordinary texture declarations differ." };
        if (raster is null)
            return result with { UnsupportedReason = dictionaryReason ?? $"Missing or ambiguous original WORLD raster '{texture.Name}'." };
        if (texture is { Flags0: 1, Flags1: 0, AnimationFlags: 0 } && !usesNormalSectorPipeline)
            return result with { UnsupportedReason = "WORLD texture flag 01 requires the normal PS2 sector pipeline." };
        if (result.TextureCoordinateSet is null || result.Uv is null)
            return result with { UnsupportedReason = $"Unresolved WORLD UV flags {texture.Flags0:X2}/{texture.Flags1:X2}/{texture.AnimationFlags:X2}." };

        // 23FC34 only writes the material sampler for newly created textures. 25B940 reads the
        // resolved dictionary texture's filter; 25B98C/90 read its address modes.
        var sampler = result.Sampler!;
        if (sampler.FilterMode is not (1 or 2 or 6) || sampler.AddressU is not (1 or 3) || sampler.AddressV is not (1 or 3) ||
            (sampler.RawWord & 0xFFFF0000) != 0 || ((raster.Tex0 >> 34) & 7) != 1 ||
            (sampler.FilterMode == 6 ? raster.MipChain.Count != result.MaximumMipLevel + 1 : result.MaximumMipLevel != 0))
            return result with { UnsupportedReason = "Unresolved WORLD sampler, GS modulation or authored mip chain." };
        if (result.Uv.Mode == RwBspUvMode.Clock && (sampler.AddressU != 1 || sampler.AddressV != 1))
            return result with { UnsupportedReason = "Clock-animated WORLD texture requires original wrap evaluation." };
        return result;
    }

    private static RwBspColorEquation? Decode(ulong alpha) => (alpha & ~0xFF00000000UL) switch
    {
        0 => RwBspColorEquation.SourceColor,
        0x44 => RwBspColorEquation.SourceOver,
        0x68 => RwBspColorEquation.AddFixed,
        0x62 => RwBspColorEquation.SubtractFixed,
        _ => null
    };
}
