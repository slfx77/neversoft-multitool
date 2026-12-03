// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. The register layouts are those of
// Sony's GS User's Manual v6.0 (general-purpose register tables). Written from that manual and from prose
// descriptions of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>Reads bit fields out of a 64-bit register value.</summary>
internal static class GsBits
{
    /// <summary>
    ///     The <paramref name="count" /> bits of <paramref name="value" /> starting at bit <paramref name="first" />.
    /// </summary>
    public static uint Field(ulong value, int first, int count)
    {
        return (uint)((value >> first) & ((1UL << count) - 1));
    }

    /// <summary>Whether bit <paramref name="bit" /> of <paramref name="value" /> is set.</summary>
    public static bool Flag(ulong value, int bit)
    {
        return ((value >> bit) & 1) != 0;
    }
}

/// <summary>TEX0: where a texture and its colour look-up table are, and how the texture is applied.</summary>
internal readonly record struct GsTex0(ulong Raw)
{
    /// <summary>Texture base pointer, in blocks.</summary>
    public uint Tbp => GsBits.Field(Raw, 0, 14);

    /// <summary>Texture buffer width, in units of 64 texels.</summary>
    public uint Tbw => GsBits.Field(Raw, 14, 6);

    /// <summary>Texel storage format.</summary>
    public uint Psm => GsBits.Field(Raw, 20, 6);

    /// <summary>The exponent of the width.</summary>
    public int Tw => (int)GsBits.Field(Raw, 26, 4);

    /// <summary>The exponent of the height.</summary>
    public int Th => (int)GsBits.Field(Raw, 30, 4);

    /// <summary>Width in texels: two to the power TW, not limited here.</summary>
    public int Width => 1 << Tw;

    /// <summary>Height in texels: two to the power TH, not limited here.</summary>
    public int Height => 1 << Th;

    /// <summary>1 when the texture's alpha is used.</summary>
    public uint Tcc => GsBits.Field(Raw, 34, 1);

    /// <summary>Texture function: 0 modulate, 1 decal, 2 highlight, 3 highlight 2.</summary>
    public uint Tfx => GsBits.Field(Raw, 35, 2);

    /// <summary>Look-up table base pointer, in blocks.</summary>
    public uint Cbp => GsBits.Field(Raw, 37, 14);

    /// <summary>Look-up table entry format.</summary>
    public uint Cpsm => GsBits.Field(Raw, 51, 4);

    /// <summary>Look-up table storage mode.</summary>
    public uint Csm => GsBits.Field(Raw, 55, 1);

    /// <summary>Look-up table entry offset, in units of 16 entries.</summary>
    public uint Csa => GsBits.Field(Raw, 56, 5);

    /// <summary>Look-up table load control.</summary>
    public uint Cld => GsBits.Field(Raw, 61, 3);
}

/// <summary>TEX1: filtering and level-of-detail controls.</summary>
internal readonly record struct GsTex1(ulong Raw)
{
    public uint Lcm => GsBits.Field(Raw, 0, 1);
    public uint Mxl => GsBits.Field(Raw, 2, 3);
    public uint Mmag => GsBits.Field(Raw, 5, 1);
    public uint Mmin => GsBits.Field(Raw, 6, 3);
}

/// <summary>CLAMP: the wrap mode of each texture axis and its region limits or mask and fixed bits.</summary>
internal readonly record struct GsClamp(ulong Raw)
{
    public uint Wms => GsBits.Field(Raw, 0, 2);
    public uint Wmt => GsBits.Field(Raw, 2, 2);
    public uint MinU => GsBits.Field(Raw, 4, 10);
    public uint MaxU => GsBits.Field(Raw, 14, 10);
    public uint MinV => GsBits.Field(Raw, 24, 10);
    public uint MaxV => GsBits.Field(Raw, 34, 10);
}

/// <summary>ALPHA: the blend equation's four selectors and its fixed value.</summary>
internal readonly record struct GsAlpha(ulong Raw)
{
    public uint A => GsBits.Field(Raw, 0, 2);
    public uint B => GsBits.Field(Raw, 2, 2);
    public uint C => GsBits.Field(Raw, 4, 2);
    public uint D => GsBits.Field(Raw, 6, 2);
    public uint Fix => GsBits.Field(Raw, 32, 8);
}

/// <summary>TEST: the alpha, destination alpha and depth tests.</summary>
internal readonly record struct GsTest(ulong Raw)
{
    public bool Ate => GsBits.Flag(Raw, 0);
    public uint Atst => GsBits.Field(Raw, 1, 3);
    public uint Aref => GsBits.Field(Raw, 4, 8);
    public uint Afail => GsBits.Field(Raw, 12, 2);
    public bool Date => GsBits.Flag(Raw, 14);
    public uint Datm => GsBits.Field(Raw, 15, 1);
    public bool Zte => GsBits.Flag(Raw, 16);
    public uint Ztst => GsBits.Field(Raw, 17, 2);
}

/// <summary>TEXA: the alpha given to texels and pixels that store one alpha bit or none.</summary>
internal readonly record struct GsTexa(ulong Raw)
{
    public uint Ta0 => GsBits.Field(Raw, 0, 8);
    public bool Aem => GsBits.Flag(Raw, 15);
    public uint Ta1 => GsBits.Field(Raw, 32, 8);
}

/// <summary>ZBUF: where the depth buffer is, its format and whether depth is written.</summary>
internal readonly record struct GsZbuf(ulong Raw)
{
    /// <summary>The depth buffer's first block: the register counts pages of 32 blocks.</summary>
    public uint Zbp => GsBits.Field(Raw, 0, 9) << 5;

    /// <summary>The four format bits as written.</summary>
    public uint FormatField => GsBits.Field(Raw, 24, 4);

    /// <summary>The depth storage format: the four bits with the depth formats' 0x30 added.</summary>
    public uint Format => 0x30u | FormatField;

    /// <summary>True when depth is not written.</summary>
    public bool Masked => GsBits.Flag(Raw, 32);
}

/// <summary>FRAME: the frame buffer a context draws into.</summary>
internal readonly record struct GsFrame(ulong Raw)
{
    /// <summary>The frame buffer's first block: the register counts pages of 32 blocks.</summary>
    public uint Fbp => GsBits.Field(Raw, 0, 9) << 5;

    public uint Fbw => GsBits.Field(Raw, 16, 6);
    public uint Psm => GsBits.Field(Raw, 24, 6);
    public uint Fbmsk => (uint)(Raw >> 32);

    /// <summary>The target a draw through this register writes.</summary>
    public GsFrameTarget Target => new(Fbp, Fbw, Psm, Fbmsk);
}

/// <summary>One of the two drawing contexts: the registers a draw reads through PRIM's context bit.</summary>
internal sealed class GsDrawingContext
{
    public ulong Tex0 { get; set; }
    public ulong Tex1 { get; set; }
    public ulong Clamp { get; set; }
    public ulong Frame { get; set; }
    public ulong Zbuf { get; set; }
    public ulong XyOffset { get; set; }
    public ulong Scissor { get; set; }
    public ulong Fba { get; set; }

    /// <summary>Initially (Cs - Cd) x As + Cd.</summary>
    public ulong Alpha { get; set; } = 0x44;

    /// <summary>Initially the depth test on with "greater or equal" and the alpha test off.</summary>
    public ulong Test { get; set; } = 0x0005_0000;
}

/// <summary>
///     The general registers the interpreter models, the vertex attributes latched for the next vertex, and the
///     model of the look-up table the GS keeps on the chip.
/// </summary>
internal sealed class GsRegisters
{
    /// <summary>The primitive and its attributes: initially a triangle list with every attribute off.</summary>
    public ulong Prim { get; set; } = 3;

    /// <summary>1 when the attributes come from PRIM, 0 when PRMODE supplies them.</summary>
    public ulong PrModeCont { get; set; } = 1;

    public ulong Texa { get; set; }
    public ulong FogCol { get; set; }
    public ulong Dthe { get; set; }
    public ulong Dimx { get; set; }
    public bool ColorClamp { get; set; } = true;
    public bool PixelAlphaBlend { get; set; }
    public ulong BitBltBuf { get; set; }
    public ulong TrxPos { get; set; }
    public ulong TrxReg { get; set; }
    public ulong TrxDir { get; set; }

    /// <summary>Context 1 at index 0 and context 2 at index 1.</summary>
    public GsDrawingContext[] Contexts { get; } = [new(), new()];

    public byte R { get; set; } = 128;
    public byte G { get; set; } = 128;
    public byte B { get; set; } = 128;
    public byte A { get; set; } = 128;
    public float S { get; set; }
    public float T { get; set; }
    public float Q { get; set; } = 1f;

    /// <summary>Texel coordinate in sixteenths of a texel, 14 bits.</summary>
    public int U { get; set; }

    /// <summary>Texel coordinate in sixteenths of a texel, 14 bits.</summary>
    public int V { get; set; }

    public byte Fog { get; set; } = 255;

    /// <summary>The 256-entry look-up table as it was when a TEX0 or TEX2 write loaded it, or null.</summary>
    public byte[]? ClutSnapshot { get; set; }

    /// <summary>The entry format <see cref="ClutSnapshot" /> was read in.</summary>
    public uint ClutSnapshotCpsm { get; set; }

    /// <summary>Counts the snapshots taken; part of a decoded texture's identity.</summary>
    public uint ClutGeneration { get; set; }

    /// <summary>The look-up table base latched by load controls 2 and 4.</summary>
    public uint Cbp0 { get; set; }

    /// <summary>The look-up table base latched by load controls 3 and 5.</summary>
    public uint Cbp1 { get; set; }

    /// <summary>The primitive type, 0 to 7.</summary>
    public int PrimitiveType => (int)(Prim & 7);

    public bool GouraudShading => GsBits.Flag(Prim, 3);
    public bool TextureEnabled => GsBits.Flag(Prim, 4);
    public bool FogEnabled => GsBits.Flag(Prim, 5);
    public bool BlendEnabled => GsBits.Flag(Prim, 6);

    /// <summary>True when vertices carry UV texel coordinates, false for S, T and Q.</summary>
    public bool FixedTextureCoordinates => GsBits.Flag(Prim, 8);

    /// <summary>0 for context 1, 1 for context 2.</summary>
    public int ContextIndex => (int)GsBits.Field(Prim, 9, 1);

    /// <summary>The context PRIM selects now.</summary>
    public GsDrawingContext Context => Contexts[ContextIndex];
}
