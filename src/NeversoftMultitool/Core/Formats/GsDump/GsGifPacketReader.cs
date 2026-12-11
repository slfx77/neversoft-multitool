// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Parses GIF tags with their PACKED, REGLIST and IMAGE bodies and hands each register write to the part that
///     performs it.
/// </summary>
internal sealed class GsGifPacketReader
{
    /// <summary>The size of a GIF tag and of a PACKED or IMAGE data unit, in bytes.</summary>
    private const int QwordSize = 16;

    /// <summary>The GIF tag's FLG value for PACKED data.</summary>
    private const uint FlagPacked = 0;

    /// <summary>The GIF tag's FLG value for REGLIST data.</summary>
    private const uint FlagRegList = 1;

    /// <summary>The GIF tag's FLG value for IMAGE data.</summary>
    private const uint FlagImage = 2;

    /// <summary>The register descriptor that marks an A+D qword.</summary>
    private const int DescriptorAddressData = 0xE;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>The register writes.</summary>
    private readonly GsRegisterWriter _registers;

    /// <summary>The primitive assembly.</summary>
    private readonly GsPrimitiveAssembler _primitives;

    /// <summary>The image transfers.</summary>
    private readonly GsImageTransferReceiver _transfers;

    /// <summary>Creates the packet parser over the replay state, with the collaborators it calls.</summary>
    internal GsGifPacketReader(
        GsReplayState state,
        GsReplayAudit audit,
        GsRegisterWriter registers,
        GsPrimitiveAssembler primitives,
        GsImageTransferReceiver transfers)
    {
        _state = state;
        _audit = audit;
        _registers = registers;
        _primitives = primitives;
        _transfers = transfers;
    }

    /// <summary>
    ///     Parses one transfer's data as a sequence of GIF tags and their bodies until fewer than 16 bytes remain.
    ///     The tag's EOP bit is not read. A body that runs past the end abandons the rest of the transfer.
    /// </summary>
    internal void ParseGifPackets(ReadOnlySpan<byte> data)
    {
        var cursor = 0;
        while (data.Length - cursor >= QwordSize)
        {
            var low = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(cursor, 8));
            var high = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(cursor + 8, 8));

            // GIFtag: NLOOP bits 0-14, PRE bit 46, PRIM bits 47-57, FLG bits 58-59, NREG bits 60-63 (0 means 16).
            var loops = (long)GsBits.Field(low, 0, 15);
            var hasPrim = GsBits.Flag(low, 46);
            var prim = GsBits.Field(low, 47, 11);
            var flag = GsBits.Field(low, 58, 2);
            var registerCount = (int)GsBits.Field(low, 60, 4);
            if (registerCount == 0)
            {
                registerCount = 16;
            }

            _state.Gif.GifTagCount++;
            if (hasPrim)
            {
                _registers.WritePrim(prim);
            }

            cursor += QwordSize;
            var remaining = data.Length - cursor;
            switch (flag)
            {
                case FlagPacked:
                    {
                        var size = loops * registerCount * QwordSize;
                        if (size > remaining)
                        {
                            _audit.Unsupported("truncated_packed_gif_body");
                            return;
                        }

                        ReplayPackedBody(data.Slice(cursor, (int)size), loops, registerCount, high);
                        cursor += (int)size;
                        break;
                    }
                case FlagRegList:
                    {
                        var items = loops * registerCount;
                        var size = (items * 8 + 15) / 16 * 16;
                        if (size > remaining)
                        {
                            _audit.Unsupported("truncated_reglist_gif_body");
                            return;
                        }

                        ReplayRegListBody(data.Slice(cursor, (int)size), items, registerCount, high);
                        cursor += (int)size;
                        break;
                    }
                case FlagImage:
                    {
                        var size = loops * QwordSize;
                        if (size > remaining)
                        {
                            _audit.Unsupported("truncated_image_gif_body");
                            return;
                        }

                        _transfers.AppendImageData(data.Slice(cursor, (int)size));
                        cursor += (int)size;
                        break;
                    }
                default:
                    // Kept from the earlier interpreter: FLG 3 is read as a tag without a body, although the
                    // hardware treats it as IMAGE.
                    break;
            }
        }
    }

    /// <summary>The register number of descriptor <paramref name="index" /> in a GIF tag's REGS field.</summary>
    private static int Descriptor(ulong registers, int index)
    {
        return (int)GsBits.Field(registers, index * 4, 4);
    }

    /// <summary>Hands each qword of a PACKED body to the PACKED handler with its descriptor's register.</summary>
    private void ReplayPackedBody(ReadOnlySpan<byte> body, long loops, int registerCount, ulong registers)
    {
        var offset = 0;
        for (long loop = 0; loop < loops; loop++)
        {
            for (var index = 0; index < registerCount; index++)
            {
                WritePacked(Descriptor(registers, index), body.Slice(offset, QwordSize));
                offset += QwordSize;
            }
        }
    }

    /// <summary>
    ///     Hands each 64-bit item of a REGLIST body to the register-value handler; item i goes to descriptor
    ///     i modulo NREG. The padding doubleword after an odd item count is skipped.
    /// </summary>
    private void ReplayRegListBody(ReadOnlySpan<byte> body, long items, int registerCount, ulong registers)
    {
        for (long item = 0; item < items; item++)
        {
            var value = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice((int)(item * 8), 8));
            var register = Descriptor(registers, (int)(item % registerCount));
            WriteRegister(register, value, ReadOnlySpan<byte>.Empty, packed: false);
        }
    }

    /// <summary>
    ///     Handles one PACKED qword: counts the write under the descriptor's name, then either performs an A+D
    ///     write (value in bytes 0-7, address in byte 8 alone) or passes the qword to the register-value handler.
    /// </summary>
    private void WritePacked(int register, ReadOnlySpan<byte> qword)
    {
        GsReplayAudit.Count(_state.Gif.RegisterWrites, PackedRegisterName(register));
        var value = BinaryPrimitives.ReadUInt64LittleEndian(qword[..8]);
        if (register == DescriptorAddressData)
        {
            var address = qword[8];
            GsReplayAudit.Count(_state.Gif.RegisterWrites, "AD:" + AddressDataLabel(address));
            WriteAddressData(address, value);
            return;
        }

        WriteRegister(register, value, qword, packed: true);
    }

    /// <summary>
    ///     Writes one register named by a GIF tag descriptor. In REGLIST mode the write is counted first. In
    ///     PACKED mode the packed forms of RGBAQ, ST, UV and the vertex registers read the whole qword; every
    ///     other register takes the low doubleword.
    /// </summary>
    private void WriteRegister(int register, ulong value, ReadOnlySpan<byte> qword, bool packed)
    {
        if (!packed)
        {
            GsReplayAudit.Count(_state.Gif.RegisterWrites, PackedRegisterName(register));
        }

        switch (register)
        {
            case 0x0:
                _registers.WritePrim(value);
                break;
            case 0x1:
                if (packed)
                {
                    // Kept from the earlier interpreter: the packed form leaves Q unchanged.
                    _registers.WritePackedRgbaq(qword);
                }
                else
                {
                    _registers.WriteRgbaq(value);
                }

                break;
            case 0x2:
                if (packed)
                {
                    _registers.WritePackedSt(qword);
                }
                else
                {
                    _registers.WriteSt(value);
                }

                break;
            case 0x3:
                if (packed)
                {
                    _registers.WritePackedUv(qword);
                }
                else
                {
                    _registers.WriteUv(value);
                }

                break;
            case 0x4:
            case 0x5:
                WriteVertexRegister(value, qword, packed, register == 0x4, neverKick: false);
                break;
            case 0xC:
            case 0xD:
                WriteVertexRegister(value, qword, packed, register == 0xC, neverKick: true);
                break;
            case 0xA:
                // Kept from the earlier interpreter: in PACKED mode the fog byte is the low doubleword's top
                // byte, not the hardware's packed FOG position in the upper doubleword.
                _registers.WriteFog(value);
                break;
            case 0x6:
                _registers.WriteTex0(0, value);
                break;
            case 0x7:
                _registers.WriteTex0(1, value);
                break;
            case 0x8:
                _state.Regs.Contexts[0].Clamp = value;
                break;
            case 0x9:
                _state.Regs.Contexts[1].Clamp = value;
                break;
            default:
                // 0xB has no register, 0xF is NOP, and an A+D descriptor inside REGLIST data is kept from the
                // earlier interpreter as a write that only counts.
                break;
        }
    }

    /// <summary>
    ///     Writes a vertex through the packed or 64-bit vertex handler. XYZ3 and XYZF3 never draw: kept from the
    ///     earlier interpreter, they add the vertex so strip winding parity is kept, which restarts HUD font
    ///     strips between glyphs as the reference pictures show.
    /// </summary>
    private void WriteVertexRegister(ulong value, ReadOnlySpan<byte> qword, bool packed, bool withFog, bool neverKick)
    {
        if (packed)
        {
            _primitives.WritePackedXyz(qword, withFog, neverKick);
        }
        else
        {
            _primitives.WriteXyz(value, withFog, neverKick);
        }
    }

    /// <summary>
    ///     Performs a register write addressed by an A+D qword. Addresses without an action here are only
    ///     counted.
    /// </summary>
    private void WriteAddressData(byte address, ulong value)
    {
        switch (address)
        {
            case 0x00:
                _registers.WritePrim(value);
                break;
            case 0x01:
                _registers.WriteRgbaq(value);
                break;
            case 0x02:
                _registers.WriteSt(value);
                break;
            case 0x03:
                _registers.WriteUv(value);
                break;
            case 0x04:
            case 0x05:
                _primitives.WriteXyz(value, address == 0x04, neverKick: false);
                break;
            case 0x06:
                _registers.WriteTex0(0, value);
                break;
            case 0x07:
                _registers.WriteTex0(1, value);
                break;
            case 0x08:
                _state.Regs.Contexts[0].Clamp = value;
                break;
            case 0x09:
                _state.Regs.Contexts[1].Clamp = value;
                break;
            case 0x0A:
                _registers.WriteFog(value);
                break;
            case 0x0C:
            case 0x0D:
                _primitives.WriteXyz(value, address == 0x0C, neverKick: true);
                break;
            case 0x14:
                _state.Regs.Contexts[0].Tex1 = value;
                break;
            case 0x15:
                _state.Regs.Contexts[1].Tex1 = value;
                break;
            case 0x16:
                _registers.WriteTex2(0, value);
                break;
            case 0x17:
                _registers.WriteTex2(1, value);
                break;
            case 0x18:
                _state.Regs.Contexts[0].XyOffset = value;
                break;
            case 0x19:
                _state.Regs.Contexts[1].XyOffset = value;
                break;
            case 0x1A:
                _state.Regs.PrModeCont = value;
                break;
            case 0x1B:
                _registers.WritePrMode(value);
                break;
            case 0x3B:
                _state.Regs.Texa = value;
                break;
            case 0x3D:
                _state.Regs.FogCol = value;
                break;
            case 0x3F:
                // TEXFLUSH: textures decoded before this point may be stale.
                _state.Textures.Clear();
                break;
            case 0x40:
                _state.Regs.Contexts[0].Scissor = value;
                break;
            case 0x41:
                _state.Regs.Contexts[1].Scissor = value;
                break;
            case 0x42:
                _state.Regs.Contexts[0].Alpha = value;
                break;
            case 0x43:
                _state.Regs.Contexts[1].Alpha = value;
                break;
            case 0x44:
                _state.Regs.Dimx = value;
                break;
            case 0x45:
                _state.Regs.Dthe = value;
                break;
            case 0x46:
                _state.Regs.ColorClamp = GsBits.Flag(value, 0);
                break;
            case 0x47:
                _state.Regs.Contexts[0].Test = value;
                break;
            case 0x48:
                _state.Regs.Contexts[1].Test = value;
                break;
            case 0x49:
                _state.Regs.PixelAlphaBlend = GsBits.Flag(value, 0);
                break;
            case 0x4A:
                WriteFba(0, value);
                break;
            case 0x4B:
                WriteFba(1, value);
                break;
            case 0x4C:
                _state.Regs.Contexts[0].Frame = value;
                break;
            case 0x4D:
                _state.Regs.Contexts[1].Frame = value;
                break;
            case 0x4E:
                _state.Regs.Contexts[0].Zbuf = value;
                break;
            case 0x4F:
                _state.Regs.Contexts[1].Zbuf = value;
                break;
            case 0x50:
                _state.Regs.BitBltBuf = value;
                break;
            case 0x51:
                _state.Regs.TrxPos = value;
                break;
            case 0x52:
                _state.Regs.TrxReg = value;
                break;
            case 0x53:
                // TRXDIR starts nothing by itself: IMAGE data drives host-to-local transfers.
                _state.Regs.TrxDir = value;
                break;
        }
    }

    /// <summary>
    ///     Stores FBA for a context. FBA bit 0 (forcing the stored alpha's top bit) is not modelled, so every
    ///     write that sets it is noted as unsupported.
    /// </summary>
    private void WriteFba(int context, ulong value)
    {
        _state.Regs.Contexts[context].Fba = value;
        if (GsBits.Flag(value, 0))
        {
            _audit.Unsupported("framebuffer_alpha_write");
        }
    }

    /// <summary>The name a GIF tag register descriptor is counted under; the unnamed 0xB is "?B".</summary>
    private static string PackedRegisterName(int register)
    {
        return register switch
        {
            0x0 => "PRIM",
            0x1 => "RGBAQ",
            0x2 => "ST",
            0x3 => "UV",
            0x4 => "XYZF2",
            0x5 => "XYZ2",
            0x6 => "TEX0_1",
            0x7 => "TEX0_2",
            0x8 => "CLAMP_1",
            0x9 => "CLAMP_2",
            0xA => "FOG",
            0xC => "XYZF3",
            0xD => "XYZ3",
            0xE => "A+D",
            0xF => "NOP",
            _ => $"?{register:X}"
        };
    }

    /// <summary>
    ///     The text an A+D address is counted under after "AD:": the register's name, or a question mark and the
    ///     address as two upper-case hexadecimal digits when the address has no name.
    /// </summary>
    private static string AddressDataLabel(byte address)
    {
        return address switch
        {
            0x00 => "PRIM",
            0x01 => "RGBAQ",
            0x02 => "ST",
            0x03 => "UV",
            0x04 => "XYZF2",
            0x05 => "XYZ2",
            0x06 => "TEX0_1",
            0x07 => "TEX0_2",
            0x08 => "CLAMP_1",
            0x09 => "CLAMP_2",
            0x0A => "FOG",
            0x0C => "XYZF3",
            0x0D => "XYZ3",
            0x14 => "TEX1_1",
            0x15 => "TEX1_2",
            0x16 => "TEX2_1",
            0x17 => "TEX2_2",
            0x18 => "XYOFFSET_1",
            0x19 => "XYOFFSET_2",
            0x1A => "PRMODECONT",
            0x1B => "PRMODE",
            0x1C => "TEXCLUT",
            0x22 => "SCANMSK",
            0x34 => "MIPTBP1_1",
            0x35 => "MIPTBP1_2",
            0x36 => "MIPTBP2_1",
            0x37 => "MIPTBP2_2",
            0x3B => "TEXA",
            0x3D => "FOGCOL",
            0x3F => "TEXFLUSH",
            0x40 => "SCISSOR_1",
            0x41 => "SCISSOR_2",
            0x42 => "ALPHA_1",
            0x43 => "ALPHA_2",
            0x44 => "DIMX",
            0x45 => "DTHE",
            0x46 => "COLCLAMP",
            0x47 => "TEST_1",
            0x48 => "TEST_2",
            0x49 => "PABE",
            0x4A => "FBA_1",
            0x4B => "FBA_2",
            0x4C => "FRAME_1",
            0x4D => "FRAME_2",
            0x4E => "ZBUF_1",
            0x4F => "ZBUF_2",
            0x50 => "BITBLTBUF",
            0x51 => "TRXPOS",
            0x52 => "TRXREG",
            0x53 => "TRXDIR",
            0x54 => "HWREG",
            0x60 => "SIGNAL",
            0x61 => "FINISH",
            0x62 => "LABEL",
            _ => $"?{address:X2}"
        };
    }
}
