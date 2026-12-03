// SPDX-License-Identifier: 0BSD

using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Framebuffer operations and their six-word parameter layout for the native fragment shader.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ThawWorldzoneFramebufferState(uint Test, uint FrameMask, uint FormatFlags, uint Alpha,
    uint DitherMatrixLow = 0, uint DitherMatrixHigh = 0)
{
    private const uint PsmMask = 0x3Fu;
    private const uint BlendFlag = 1u << 8;
    private const uint DepthWriteFlag = 1u << 9;
    private const uint ForceAlphaFlag = 1u << 10;
    private const uint DitherFlag = 1u << 11;
    private const uint RgbMask = 0x00FF_FFFFu;
    private const uint AlphaMask = 0xFF00_0000u;

    private uint Psm => FormatFlags & PsmMask;

    internal static ThawWorldzoneFramebufferState FromRegisters(ulong alpha, ulong test, ulong frame,
        bool blendEnabled, bool depthWrite, ulong fba = 0, ulong dthe = 0, ulong dimx = 0)
    {
        var frameRegister = new GsFrame(frame);
        var formatFlags = frameRegister.Psm;
        if (blendEnabled)
        {
            formatFlags |= BlendFlag;
        }

        if (depthWrite)
        {
            formatFlags |= DepthWriteFlag;
        }

        if ((fba & 1) != 0)
        {
            formatFlags |= ForceAlphaFlag;
        }

        if ((dthe & 1) != 0)
        {
            formatFlags |= DitherFlag;
        }

        var alphaRegister = new GsAlpha(alpha);
        var packedAlpha = (uint)(alphaRegister.Raw & 0xFFu) | (alphaRegister.Fix << 8);
        return new ThawWorldzoneFramebufferState(unchecked((uint)test), frameRegister.Fbmsk, formatFlags, packedAlpha,
            unchecked((uint)dimx), (uint)(dimx >> 32));
    }

    internal bool AcceptsTarget(uint z, uint destinationRgba, uint destinationZ)
    {
        var test = new GsTest(Test);
        var psm = Psm;
        return psm is (Ps2GsVram.PSMCT32 or Ps2GsVram.PSMCT24 or Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S) &&
               (!test.Date || psm == Ps2GsVram.PSMCT24 || destinationRgba >> 31 == test.Datm) &&
               (!test.Zte || !RejectDepth(test.Ztst, z, destinationZ));
    }

    /// <summary>Apply source alpha testing, blending and writes to an accepted target sample.</summary>
    internal WorldzoneWrites Apply(uint sourceRgba, uint z, ref uint destinationRgba, ref uint destinationZ,
        int pixelX = 0, int pixelY = 0)
    {
        var psm = Psm;
        var outcome = GsAlphaTest.Outcome(new GsTest(Test), (byte)(sourceRgba >> 24), psm);
        var writes = WorldzoneWrites.None;
        if ((FormatFlags & DepthWriteFlag) != 0 && outcome is GsAlphaOutcome.Pass or GsAlphaOutcome.FailZBufferOnly)
        {
            destinationZ = z;
            writes |= WorldzoneWrites.Depth;
        }

        if (outcome is GsAlphaOutcome.FailKeep or GsAlphaOutcome.FailZBufferOnly)
        {
            return writes;
        }

        // FBMSK is expressed in RGBA32 before the 16-bit frame format discards low channel bits.
        var storedBits = psm switch
        {
            Ps2GsVram.PSMCT24 => RgbMask,
            Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S => 0x80F8_F8F8u,
            _ => uint.MaxValue
        };
        var writable = storedBits & ~FrameMask;
        if (outcome == GsAlphaOutcome.FailRgbOnly)
        {
            writable &= RgbMask;
        }

        if (writable == 0)
        {
            return writes;
        }

        var dither = (FormatFlags & DitherFlag) != 0 && psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S
            ? DitherOffset(pixelX, pixelY) : 0;
        var colour = sourceRgba;
        if ((FormatFlags & BlendFlag) != 0)
        {
            var destination = UnpackRgba(destinationRgba);
            if (psm == Ps2GsVram.PSMCT24)
            {
                destination.A = 128;
            }
            else if (psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S)
            {
                destination = UnpackRgba(destinationRgba & storedBits);
            }

            var fix = (Alpha >> 8) & 0xFFu;
            var alpha = new GsAlpha((Alpha & 0xFFu) | ((ulong)fix << 32));
            var blended = GsAlphaBlend.Blend(alpha, UnpackRgba(sourceRgba), destination, dither);
            colour = PackRgba(blended.R, blended.G, blended.B, blended.A);
        }
        else if (dither != 0)
        {
            var source = UnpackRgba(sourceRgba);
            colour = PackRgba(GsAlphaBlend.FloorClampByte(source.R + dither),
                GsAlphaBlend.FloorClampByte(source.G + dither), GsAlphaBlend.FloorClampByte(source.B + dither), source.A);
        }

        if ((FormatFlags & ForceAlphaFlag) != 0)
        {
            colour |= 0x8000_0000u;
        }

        destinationRgba = (destinationRgba & ~writable) | (colour & writable);
        if (psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S)
        {
            destinationRgba &= storedBits;
        }

        if ((writable & RgbMask) != 0)
        {
            writes |= WorldzoneWrites.Rgb;
        }

        if ((writable & AlphaMask) != 0)
        {
            writes |= WorldzoneWrites.Alpha;
        }

        return writes;
    }

    private int DitherOffset(int pixelX, int pixelY)
    {
        var matrix = DitherMatrixLow | ((ulong)DitherMatrixHigh << 32);
        var shift = 4 * ((pixelY & 3) * 4 + (pixelX & 3));
        var value = (int)((matrix >> shift) & 7);
        return (value ^ 4) - 4;
    }

    private static bool RejectDepth(uint mode, uint z, uint destinationZ)
    {
        return mode switch
        {
            0 => true,
            2 => z < destinationZ,
            3 => z <= destinationZ,
            _ => false
        };
    }

    internal static (byte R, byte G, byte B, byte A) UnpackRgba(uint colour)
    {
        return ((byte)colour, (byte)(colour >> 8), (byte)(colour >> 16), (byte)(colour >> 24));
    }

    internal static uint PackRgba(byte r, byte g, byte b, byte a)
    {
        return r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
    }
}
