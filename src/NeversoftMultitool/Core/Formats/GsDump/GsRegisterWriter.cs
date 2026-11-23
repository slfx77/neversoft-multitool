// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>The register writes that carry drawing state, and the model of the on-chip look-up table.</summary>
internal sealed class GsRegisterWriter
{
    /// <summary>The PRIM bits a write may set: the primitive type and the attribute bits 3 to 10.</summary>
    private const ulong PrimWritableBits = 0x7FF;

    /// <summary>The PRIM attribute bits 3 to 10 (IIP, TME, FGE, ABE, AA1, FST, CTXT, FIX).</summary>
    private const ulong PrimAttributeBits = 0x7F8;

    /// <summary>The PRIM primitive-type bits 0 to 2.</summary>
    private const ulong PrimTypeBits = 0x7;

    /// <summary>
    ///     The TEX0 bits a TEX2 write replaces: PSM (bits 20 to 25) and CBP, CPSM, CSM, CSA and CLD (bits 37 to 63).
    /// </summary>
    private const ulong Tex2MergedBits = (0x3FUL << 20) | (ulong.MaxValue << 37);

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>Creates the register writer over the replay state.</summary>
    internal GsRegisterWriter(GsReplayState state)
    {
        _state = state;
    }

    /// <summary>
    ///     Writes PRIM, from the register or from a GIF tag's PRE field. With PRMODECONT.AC = 1 the low 11 bits
    ///     replace the latched value; with AC = 0 only the primitive type changes and the attributes stay as PRMODE
    ///     set them. Every write empties the vertex queue, kept from the earlier interpreter so that consecutive
    ///     strips do not draw bridging triangles.
    /// </summary>
    internal void WritePrim(ulong value)
    {
        if ((_state.Regs.PrModeCont & 1) != 0)
        {
            _state.Regs.Prim = value & PrimWritableBits;
        }
        else
        {
            _state.Regs.Prim = (_state.Regs.Prim & PrimAttributeBits) | (value & PrimTypeBits);
        }

        _state.Queue.Clear();
    }

    /// <summary>
    ///     Writes PRMODE. It is ignored, queue included, while PRMODECONT.AC = 1; otherwise its attribute bits
    ///     3 to 10 replace PRIM's and the vertex queue is emptied.
    /// </summary>
    internal void WritePrMode(ulong value)
    {
        if ((_state.Regs.PrModeCont & 1) != 0)
        {
            return;
        }

        _state.Regs.Prim = (value & PrimAttributeBits) | (_state.Regs.Prim & PrimTypeBits);
        _state.Queue.Clear();
    }

    /// <summary>
    ///     Writes RGBAQ from a 64-bit value: the four colour bytes from bits 0 to 31, and Q from bits 32 to 63 read
    ///     as a single only when those bits are not all zero (kept from the earlier interpreter: a zero Q field
    ///     leaves Q unchanged).
    /// </summary>
    internal void WriteRgbaq(ulong value)
    {
        _state.Regs.R = (byte)value;
        _state.Regs.G = (byte)(value >> 8);
        _state.Regs.B = (byte)(value >> 16);
        _state.Regs.A = (byte)(value >> 24);
        var qBits = (uint)(value >> 32);
        if (qBits != 0)
        {
            _state.Regs.Q = BitConverter.UInt32BitsToSingle(qBits);
        }
    }

    /// <summary>Writes RGBAQ in packed form: the low byte of each of the four words; Q is not touched.</summary>
    internal void WritePackedRgbaq(ReadOnlySpan<byte> qword)
    {
        _state.Regs.R = qword[0];
        _state.Regs.G = qword[4];
        _state.Regs.B = qword[8];
        _state.Regs.A = qword[12];
    }

    /// <summary>Writes ST from a 64-bit value: S from the low word and T from the high word; Q is unchanged.</summary>
    internal void WriteSt(ulong value)
    {
        _state.Regs.S = BitConverter.UInt32BitsToSingle((uint)value);
        _state.Regs.T = BitConverter.UInt32BitsToSingle((uint)(value >> 32));
    }

    /// <summary>Writes ST in packed form: S, T and Q are the first three words as singles; Q is always set.</summary>
    internal void WritePackedSt(ReadOnlySpan<byte> qword)
    {
        _state.Regs.S = BinaryPrimitives.ReadSingleLittleEndian(qword);
        _state.Regs.T = BinaryPrimitives.ReadSingleLittleEndian(qword[4..]);
        _state.Regs.Q = BinaryPrimitives.ReadSingleLittleEndian(qword[8..]);
    }

    /// <summary>Writes UV from a 64-bit value: U from bits 0 to 13 and V from bits 16 to 29.</summary>
    internal void WriteUv(ulong value)
    {
        _state.Regs.U = (int)(value & 0x3FFF);
        _state.Regs.V = (int)((value >> 16) & 0x3FFF);
    }

    /// <summary>Writes UV in packed form: the low 14 bits of the first and of the second word.</summary>
    internal void WritePackedUv(ReadOnlySpan<byte> qword)
    {
        _state.Regs.U = (int)(BinaryPrimitives.ReadUInt32LittleEndian(qword) & 0x3FFF);
        _state.Regs.V = (int)(BinaryPrimitives.ReadUInt32LittleEndian(qword[4..]) & 0x3FFF);
    }

    /// <summary>Writes FOG: the fog coefficient F is bits 56 to 63.</summary>
    internal void WriteFog(ulong value)
    {
        _state.Regs.Fog = (byte)(value >> 56);
    }

    /// <summary>
    ///     Writes TEX0_1 (context 0) or TEX0_2 (context 1): counts the value, stores it whole in that context and
    ///     runs the look-up table load. The vertex queue is kept.
    /// </summary>
    internal void WriteTex0(int context, ulong value)
    {
        var index = Math.Clamp(context, 0, 1);
        GsReplayAudit.Count(_state.Tex0Writes, value);
        _state.Regs.Contexts[index].Tex0 = value;
        LoadClut(value);
    }

    /// <summary>
    ///     Writes TEX2_1 or TEX2_2: the context's TEX0 with PSM and the look-up table fields (CBP, CPSM, CSM, CSA,
    ///     CLD) taken from the value, then written through the whole TEX0 path.
    /// </summary>
    internal void WriteTex2(int context, ulong value)
    {
        var index = Math.Clamp(context, 0, 1);
        var merged = (_state.Regs.Contexts[index].Tex0 & ~Tex2MergedBits) | (value & Tex2MergedBits);
        WriteTex0(index, merged);
    }

    /// <summary>
    ///     Models the look-up table load that a TEX0 or TEX2 write triggers. TEX0.CLD decides: 1 to 3 load, 4 loads
    ///     when CBP differs from CBP0, 5 when it differs from CBP1, 0, 6 and 7 never. CLD 2 and 4 latch CBP0, 3 and 5
    ///     latch CBP1, whether a load happens or not. Only 256-entry tables (PSMT8, PSMT8H) are copied, read from
    ///     local memory now, so that later writes to the table's area leave a loaded table alone; this is kept from
    ///     the earlier interpreter because a game cycles several tables through one small pool. 16-entry tables
    ///     keep reading live memory.
    /// </summary>
    internal void LoadClut(ulong tex0)
    {
        var fields = new GsTex0(tex0);
        if (!UsesClutLoad(fields.Psm))
        {
            return;
        }

        var cbp = fields.Cbp;
        var load = fields.Cld switch
        {
            1 or 2 or 3 => true,
            4 => cbp != _state.Regs.Cbp0,
            5 => cbp != _state.Regs.Cbp1,
            _ => false
        };

        if (fields.Cld is 2 or 4)
        {
            _state.Regs.Cbp0 = cbp;
        }
        else if (fields.Cld is 3 or 5)
        {
            _state.Regs.Cbp1 = cbp;
        }

        if (!load)
        {
            return;
        }

        if (fields.Psm != Ps2GsVram.PSMT8 && fields.Psm != GsTextureStore.PsmT8H)
        {
            return;
        }

        var table = ThawZoneTexVramSupport.FetchClut(_state.Vram, Ps2GsVram.PSMT8, cbp, fields.Cpsm, fields.Csm);
        if (table is null)
        {
            return;
        }

        _state.Regs.ClutSnapshot = table;
        _state.Regs.ClutSnapshotCpsm = fields.Cpsm;
        _state.Regs.ClutGeneration++;
    }

    /// <summary>The PSMT4HL storage format: 4-bit indices in bits 24 to 27 of a 32-bit word.</summary>
    private const uint PsmT4HL = 0x24;

    /// <summary>The PSMT4HH storage format: 4-bit indices in bits 28 to 31 of a 32-bit word.</summary>
    private const uint PsmT4HH = 0x2C;

    /// <summary>
    ///     True for the storage formats whose texels index a look-up table: PSMT8, PSMT4, PSMT8H, PSMT4HL and
    ///     PSMT4HH.
    /// </summary>
    private static bool UsesClutLoad(uint psm)
    {
        return psm is Ps2GsVram.PSMT8 or Ps2GsVram.PSMT4 or GsTextureStore.PsmT8H or PsmT4HL or PsmT4HH;
    }
}
