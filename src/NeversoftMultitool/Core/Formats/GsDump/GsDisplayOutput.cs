// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Buffers.Binary;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Reads frame buffers from local memory, takes per-draw render-target snapshots and composes the presented picture
///     from the display registers.
/// </summary>
internal sealed class GsDisplayOutput
{
    /// <summary>The privileged register block must reach through BGCOLOR (offset 224, eight bytes).</summary>
    private const int DisplayRegisterBlockMinimum = 232;

    /// <summary>Byte offset of PMODE in the privileged register block.</summary>
    private const int PmodeOffset = 0;

    /// <summary>Byte offset of DISPFB1.</summary>
    private const int Dispfb1Offset = 112;

    /// <summary>Byte offset of DISPLAY1.</summary>
    private const int Display1Offset = 128;

    /// <summary>Byte offset of DISPFB2.</summary>
    private const int Dispfb2Offset = 144;

    /// <summary>Byte offset of DISPLAY2.</summary>
    private const int Display2Offset = 160;

    /// <summary>Byte offset of BGCOLOR.</summary>
    private const int BgColorOffset = 224;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>Creates the display output over the replay state, with the collaborators it calls.</summary>
    internal GsDisplayOutput(GsReplayState state, GsReplayAudit audit)
    {
        _state = state;
        _audit = audit;
    }

    /// <summary>
    ///     Composes the presented picture into the output buffer from the dump's privileged registers: PMODE,
    ///     both read circuits (DISPFB1/DISPLAY1 and DISPFB2/DISPLAY2) and BGCOLOR, and fills the display audit.
    /// </summary>
    internal void Present(GsDumpFile dump)
    {
        var registers = dump.Registers;
        if (registers.Length < DisplayRegisterBlockMinimum)
        {
            _audit.Unsupported("display_registers_missing");
            return;
        }

        var pmode = ReadPrivileged(registers, PmodeOffset);
        var bgColor = ReadPrivileged(registers, BgColorOffset);

        // PMODE: EN1 bit 0, EN2 bit 1, MMOD bit 5, AMOD bit 6, SLBG bit 7, ALP bits 8-15.
        var en1 = GsBits.Flag(pmode, 0);
        var en2 = GsBits.Flag(pmode, 1);
        var mmod = GsBits.Flag(pmode, 5);
        var amod = GsBits.Flag(pmode, 6);
        var slbg = GsBits.Flag(pmode, 7);
        var alp = GsBits.Field(pmode, 8, 8);
        _state.Render.PmodeRaw = pmode;
        _state.Render.PmodeEn1 = en1;
        _state.Render.PmodeEn2 = en2;
        _state.Render.PmodeMmod = mmod;
        _state.Render.PmodeAmod = amod;
        _state.Render.PmodeSlbg = slbg;
        _state.Render.PmodeAlp = alp;
        _state.Render.BgColor = (uint)(bgColor & 0xFF_FFFF);
        if (amod)
        {
            // Kept from the earlier interpreter: PMODE.AMOD (which circuit's alpha the blend uses) is not modelled.
            _audit.Approximation("pcrtc_amod_ignored");
        }

        var circuit1 = ReadDisplayCircuit(0, en1, ReadPrivileged(registers, Dispfb1Offset),
            ReadPrivileged(registers, Display1Offset));
        var circuit2 = ReadDisplayCircuit(1, en2, ReadPrivileged(registers, Dispfb2Offset),
            ReadPrivileged(registers, Display2Offset));
        _state.Render.PresentedCircuits.Add(circuit1.Row);
        _state.Render.PresentedCircuits.Add(circuit2.Row);

        if (!en1 && !en2)
        {
            _audit.Unsupported("display_no_active_circuit");
            return;
        }

        if (en1 && circuit1.Pixels is null)
        {
            _audit.Unsupported(DisplayPsmLabel(circuit1.Row.Psm));
            return;
        }

        if (en2 && circuit2.Pixels is null)
        {
            _audit.Unsupported(DisplayPsmLabel(circuit2.Row.Psm));
            return;
        }

        var front = en1 ? circuit1.Row : circuit2.Row;
        _state.Render.PresentedFramebufferKey = front.Key;
        _state.Render.PresentedFramebufferFbp = front.Fbp;
        _state.Render.PresentedFramebufferFbw = front.Fbw;
        _state.Render.PresentedFramebufferWidth = front.Width;
        _state.Render.PresentedFramebufferHeight = front.Height;
        _state.Render.PresentedFramebufferPsm = front.Psm;
        _state.Render.PresentedFramebufferNonBlackPixels = front.NonBlackPixels;

        var nonBlack = (en1 ? circuit1.Row.NonBlackPixels : 0) + (en2 ? circuit2.Row.NonBlackPixels : 0);
        if (nonBlack < 1)
        {
            // Kept from the earlier interpreter: only a picture with no lit pixel at all is rejected, so sparse
            // overlay or background-only frames are still shown.
            _audit.Unsupported("display_framebuffer_blank");
            return;
        }

        MergeCircuits(circuit1, circuit2, en1, en2, mmod, slbg, alp, bgColor);
        _state.Render.PresentedFramebuffer = true;
    }

    /// <summary>
    ///     Writes the merged picture of the two circuits into the output buffer, top-left aligned over opaque black.
    ///     The colour follows PMODE: a lone circuit 2, or a lone circuit 1 without SLBG, is copied; otherwise
    ///     circuit 1 is blended over the back colour (BGCOLOR when SLBG is set or circuit 2 is off, else circuit 2)
    ///     with ALP / 255 when MMOD is set or circuit 1's alpha / 128, limited to 1, when it is not.
    /// </summary>
    private void MergeCircuits(DisplayCircuit circuit1, DisplayCircuit circuit2, bool en1, bool en2, bool mmod,
        bool slbg, uint alp, ulong bgColor)
    {
        var output = _state.Output;
        Array.Clear(output);
        for (var alpha = 3; alpha < output.Length; alpha += 4)
        {
            output[alpha] = 255;
        }

        var widest = Math.Max(en1 ? circuit1.Row.Width : 0, en2 ? circuit2.Row.Width : 0);
        var tallest = Math.Max(en1 ? circuit1.Row.Height : 0, en2 ? circuit2.Row.Height : 0);
        var width = Math.Min(_state.Width, widest);
        var height = Math.Min(_state.Height, tallest);
        var background = (R: (byte)bgColor, G: (byte)(bgColor >> 8), B: (byte)(bgColor >> 16));
        var constantFactor = alp / 255f;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var first = circuit1.Sample(x, y);
                var second = circuit2.Sample(x, y);
                byte red;
                byte green;
                byte blue;
                if (!en1 && en2)
                {
                    (red, green, blue) = (second.R, second.G, second.B);
                }
                else if (en1 && !en2 && !slbg)
                {
                    // Kept from the earlier interpreter: a single circuit without SLBG is not blended, so a
                    // stray ALP does not dim it.
                    (red, green, blue) = (first.R, first.G, first.B);
                }
                else
                {
                    var back = slbg || !en2 ? background : (second.R, second.G, second.B);
                    var factor = mmod ? constantFactor : Math.Clamp(first.A / 128f, 0f, 1f);
                    red = BlendDisplayChannel(first.R, back.R, factor);
                    green = BlendDisplayChannel(first.G, back.G, factor);
                    blue = BlendDisplayChannel(first.B, back.B, factor);
                }

                var offset = (y * _state.Width + x) * 4;
                output[offset] = red;
                output[offset + 1] = green;
                output[offset + 2] = blue;
                output[offset + 3] = 255;
            }
        }
    }

    /// <summary>
    ///     One channel of the circuit merge: front x factor + back x (1 - factor) in single precision, rounded to
    ///     the nearest integer with ties to even and limited to 0..255.
    /// </summary>
    private static byte BlendDisplayChannel(byte front, byte back, float factor)
    {
        var value = MathF.Round(front * factor + back * (1f - factor), MidpointRounding.ToEven);
        return (byte)Math.Clamp(value, 0f, 255f);
    }

    /// <summary>
    ///     Reads one read circuit: decodes DISPFB (FBP bits 0-8 in pages of 32 blocks, FBW bits 9-14, PSM bits
    ///     15-19, DBX bits 32-42, DBY bits 43-53) and DISPLAY (DX bits 0-11, DY bits 12-22, MAGH bits 23-26 plus 1,
    ///     MAGV bits 27-28 plus 1, DW bits 32-43 plus 1, DH bits 44-54 plus 1), fills its audit row and, when the
    ///     circuit is enabled, reads its pixels.
    /// </summary>
    private DisplayCircuit ReadDisplayCircuit(int index, bool enabled, ulong dispfb, ulong display)
    {
        var fbp = GsBits.Field(dispfb, 0, 9) * 32;
        var fbw = GsBits.Field(dispfb, 9, 6);
        var psm = GsBits.Field(dispfb, 15, 5);
        var dbx = (int)GsBits.Field(dispfb, 32, 11);
        var dby = (int)GsBits.Field(dispfb, 43, 11);
        var dx = (int)GsBits.Field(display, 0, 12);
        var dy = (int)GsBits.Field(display, 12, 11);
        var magh = (int)GsBits.Field(display, 23, 4) + 1;
        var magv = (int)GsBits.Field(display, 27, 2) + 1;
        var dw = (int)GsBits.Field(display, 32, 12) + 1;
        var dh = (int)GsBits.Field(display, 44, 11) + 1;

        // Kept from the earlier interpreter: the circuit is shown 1:1 at its source size; magnification, DX and
        // DY are recorded only.
        var width = Math.Clamp(dw / magh, 1, _state.Width);
        var height = Math.Clamp(dh / magv, 1, _state.Height);

        var row = new GsPresentedCircuitAudit
        {
            Circuit = index,
            Enabled = enabled,
            Key = GsReplayAudit.FrameKey(new GsFrameTarget(fbp, fbw, psm, 0)),
            Fbp = fbp,
            Fbw = fbw,
            Psm = psm,
            Width = width,
            Height = height,
            Dbx = dbx,
            Dby = dby,
            Dx = dx,
            Dy = dy,
            Dw = dw,
            Dh = dh,
            Magh = magh,
            Magv = magv
        };

        byte[]? pixels = null;
        if (enabled)
        {
            pixels = ReadCircuitFromSurface(fbp, fbw, psm, dbx, dby, width, height)
                     ?? ReadCircuitFromMemory(fbp, fbw, psm, width, height);
            if (pixels is not null)
            {
                row.NonBlackPixels = CountNonBlack(pixels);
            }
        }

        return new DisplayCircuit(row, pixels);
    }

    /// <summary>
    ///     A circuit's pixels from the render-target surface of exactly its FBP, FBW and PSM, starting at DBX, DBY;
    ///     null when there is no such surface. Kept from the earlier interpreter: the isolated surface is preferred
    ///     to local memory because a buffer written at several widths leaves stripes in shared memory. Alpha is
    ///     the surface's for PSMCT32, PSMCT16 and PSMCT16S (0 or 128 from the stored bit for the 16-bit ones) and
    ///     255 for the other formats; pixels outside the surface are (0, 0, 0, 0).
    /// </summary>
    private byte[]? ReadCircuitFromSurface(uint fbp, uint fbw, uint psm, int dbx, int dby, int width, int height)
    {
        if (!_state.Targets.TryGetDisplaySurface(fbp, fbw, psm, out var surface, out var surfaceWidth,
                out var surfaceHeight))
        {
            return null;
        }

        var keepAlpha = psm is Ps2GsVram.PSMCT32 or Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var sourceY = dby + y;
            if (sourceY >= surfaceHeight)
            {
                break;
            }

            for (var x = 0; x < width; x++)
            {
                var sourceX = dbx + x;
                if (sourceX >= surfaceWidth)
                {
                    break;
                }

                var from = (sourceY * surfaceWidth + sourceX) * 4;
                var to = (y * width + x) * 4;
                pixels[to] = surface[from];
                pixels[to + 1] = surface[from + 1];
                pixels[to + 2] = surface[from + 2];
                pixels[to + 3] = keepAlpha ? surface[from + 3] : (byte)255;
            }
        }

        return pixels;
    }

    /// <summary>
    ///     A circuit's pixels read from local memory at the buffer's origin; DBX and DBY are not applied on this
    ///     path (kept from the earlier interpreter). PSMCT16 and PSMCT16S take alpha 128 from a set bit 15 and 0
    ///     otherwise, without TEXA; the other formats are read as <see cref="ReadFrameRaw" /> reads them.
    /// </summary>
    private byte[]? ReadCircuitFromMemory(uint fbp, uint fbw, uint psm, int width, int height)
    {
        return psm switch
        {
            Ps2GsVram.PSMCT16 => Expand16BitPixels(_state.Vram.ReadRectPSMCT16(fbp, fbw, width, height), true),
            Ps2GsVram.PSMCT16S => Expand16BitPixels(_state.Vram.ReadRectPSMCT16S(fbp, fbw, width, height), true),
            _ => ReadFrameRaw(fbp, fbw, psm, width, height)
        };
    }

    /// <summary>
    ///     Reads a frame buffer from local memory at the buffer's origin as four bytes a pixel with alpha 255:
    ///     PSMCT32, PSMCT24, PSMZ32 and PSMZ24 give their low three bytes as colour, the 16-bit colour and depth
    ///     formats are expanded from 5:5:5. Null for any other format.
    /// </summary>
    internal byte[]? ReadFrame(uint fbp, uint fbw, uint psm, int width, int height)
    {
        switch (psm)
        {
            case Ps2GsVram.PSMCT32:
            case Ps2GsVram.PSMCT24:
                return Opaque(_state.Vram.ReadRectPSMCT32(fbp, fbw, width, height));
            case Ps2GsVram.PSMZ32:
                return Opaque(_state.Vram.ReadRectPSMZ32(fbp, fbw, width, height));
            case Ps2GsVram.PSMZ24:
                return Opaque(_state.Vram.ReadRectPSMZ24(fbp, fbw, width, height));
            case Ps2GsVram.PSMCT16:
                return Expand16BitPixels(_state.Vram.ReadRectPSMCT16(fbp, fbw, width, height), false);
            case Ps2GsVram.PSMCT16S:
                return Expand16BitPixels(_state.Vram.ReadRectPSMCT16S(fbp, fbw, width, height), false);
            case Ps2GsVram.PSMZ16:
                return Expand16BitPixels(_state.Vram.ReadRectPSMZ16(fbp, fbw, width, height), false);
            case Ps2GsVram.PSMZ16S:
                return Expand16BitPixels(_state.Vram.ReadRectPSMZ16S(fbp, fbw, width, height), false);
            default:
                return null;
        }
    }

    /// <summary>
    ///     Like <see cref="ReadFrame" />, except that PSMCT32 and PSMZ32 keep the stored fourth byte of each word as
    ///     alpha.
    /// </summary>
    internal byte[]? ReadFrameRaw(uint fbp, uint fbw, uint psm, int width, int height)
    {
        return psm switch
        {
            Ps2GsVram.PSMCT32 => _state.Vram.ReadRectPSMCT32(fbp, fbw, width, height),
            Ps2GsVram.PSMZ32 => _state.Vram.ReadRectPSMZ32(fbp, fbw, width, height),
            _ => ReadFrame(fbp, fbw, psm, width, height)
        };
    }

    /// <summary>
    ///     The number of four-byte pixels whose red, green or blue byte is not zero; alpha is ignored. The scan
    ///     stops when fewer than three bytes remain.
    /// </summary>
    internal static long CountNonBlack(ReadOnlySpan<byte> rgba)
    {
        long count = 0;
        for (var offset = 0; offset + 2 < rgba.Length; offset += 4)
        {
            if (rgba[offset] != 0 || rgba[offset + 1] != 0 || rgba[offset + 2] != 0)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    ///     After a draw, hands the frame buffer it wrote to the render-target snapshot sink when the save options
    ///     select this draw: draw index (the draws counted so far) from the start for the count given, the FBP
    ///     filter, and, when asked, only on a change of FBP, FBW or PSM. Kept from the earlier interpreter: the
    ///     raw alpha and the change-only mode line the snapshots up with a reference renderer's per-batch dumps.
    /// </summary>
    internal void MaybeSaveTarget(GsFrameTarget target)
    {
        var sink = _state.Options.SaveRtSink;
        if (sink is null)
        {
            return;
        }

        var drawIndex = _state.Render.DrawsSeen;
        if (drawIndex < _state.Options.SaveRtStart)
        {
            return;
        }

        if (_state.Options.SaveRtCount is { } count && drawIndex >= (long)_state.Options.SaveRtStart + count)
        {
            return;
        }

        if (_state.Options.SaveRtFbp is { } onlyFbp && onlyFbp != target.Fbp)
        {
            return;
        }

        if (_state.Options.SaveRtOnStateTransition)
        {
            var transitionKey = ((ulong)target.Fbp << 32) | ((ulong)target.Fbw << 16) | target.Psm;
            if (transitionKey == _state.LastSavedTarget)
            {
                return;
            }

            _state.LastSavedTarget = transitionKey;
        }

        var width = (int)Math.Clamp(target.Fbw * 64L, 1L, _state.Width);
        var height = _state.Height;
        if (_state.Render.FramebufferTargets.TryGetValue(GsReplayAudit.FrameKey(target), out var row) &&
            row.WriteBounds is { } bounds)
        {
            height = Math.Clamp(bounds.Y + bounds.Height, 1, _state.Height);
        }

        var pixels = ReadFrameRaw(target.Fbp, target.Fbw, target.Psm, width, height);
        if (pixels is null)
        {
            return;
        }

        sink(new GsDrawRtSnapshot(drawIndex, target.Fbp, target.Fbw, target.Psm, target.Fbmsk, width, height,
            pixels));
    }

    /// <summary>Reads one little-endian 64-bit privileged register at a byte offset of the register block.</summary>
    private static ulong ReadPrivileged(byte[] registers, int offset)
    {
        return BinaryPrimitives.ReadUInt64LittleEndian(registers.AsSpan(offset, 8));
    }

    /// <summary>The unsupported-state label for a circuit whose format could not be read.</summary>
    private static string DisplayPsmLabel(uint psm)
    {
        return "display_psm_0x" + psm.ToString("X2", CultureInfo.InvariantCulture);
    }

    /// <summary>Sets every fourth byte (the alpha of each pixel) of the plane to 255 and returns it.</summary>
    private static byte[] Opaque(byte[] rgba)
    {
        for (var alpha = 3; alpha < rgba.Length; alpha += 4)
        {
            rgba[alpha] = 255;
        }

        return rgba;
    }

    /// <summary>
    ///     Expands 16-bit pixels, low byte first, to four bytes each: red bits 0-4, green bits 5-9 and blue bits
    ///     10-14, each widened from 5 to 8 bits as (v shifted left 3) or (v shifted right 2). Alpha is 128 when bit
    ///     15 is set and 0 when it is clear if <paramref name="alphaFromBit" />, else 255.
    /// </summary>
    private static byte[] Expand16BitPixels(byte[] halves, bool alphaFromBit)
    {
        var count = halves.Length / 2;
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(halves.AsSpan(i * 2, 2));
            var to = i * 4;
            rgba[to] = Widen5(value & 0x1F);
            rgba[to + 1] = Widen5((value >> 5) & 0x1F);
            rgba[to + 2] = Widen5((value >> 10) & 0x1F);
            if (alphaFromBit)
            {
                rgba[to + 3] = (value & 0x8000) != 0 ? (byte)128 : (byte)0;
            }
            else
            {
                rgba[to + 3] = 255;
            }
        }

        return rgba;
    }

    /// <summary>Widens a 5-bit channel to 8 bits by repeating its top three bits below it.</summary>
    private static byte Widen5(int value)
    {
        return (byte)((value << 3) | (value >> 2));
    }

    /// <summary>One read circuit as the merge sees it: its audit row and its pixels, if any were read.</summary>
    private sealed class DisplayCircuit(GsPresentedCircuitAudit row, byte[]? pixels)
    {
        /// <summary>The circuit's audit row; its width and height are the source size.</summary>
        public GsPresentedCircuitAudit Row { get; } = row;

        /// <summary>The circuit's pixels, source width by source height, or null.</summary>
        public byte[]? Pixels { get; } = pixels;

        /// <summary>
        ///     The circuit's pixel at (x, y), or (0, 0, 0, 0) when the circuit has no pixels (disabled or unread)
        ///     or the position is outside its source size.
        /// </summary>
        public (byte R, byte G, byte B, byte A) Sample(int x, int y)
        {
            if (Pixels is null || x >= Row.Width || y >= Row.Height)
            {
                return default;
            }

            var offset = (y * Row.Width + x) * 4;
            return (Pixels[offset], Pixels[offset + 1], Pixels[offset + 2], Pixels[offset + 3]);
        }
    }
}
