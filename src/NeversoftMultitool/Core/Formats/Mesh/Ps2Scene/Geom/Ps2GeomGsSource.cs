using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Retains presence separately from values, including explicit zero-valued GS writes.</summary>
internal static class Ps2GeomGsSource
{
    internal const GsRegisterMask LegacyRegisters = (GsRegisterMask)((1 << 9) - 1);

    /// <summary>Applies one recognized global or context-one A+D register write.</summary>
    internal static void Apply(ref Ps2GeomGsContext context, uint register, ulong value)
    {
        var present = register switch
        {
            0x00 => GsRegisterMask.Prim,
            0x06 => GsRegisterMask.Tex0,
            0x14 => GsRegisterMask.Tex1,
            0x34 => GsRegisterMask.MipTbp1,
            0x36 => GsRegisterMask.MipTbp2,
            0x08 => GsRegisterMask.Clamp1,
            0x42 => GsRegisterMask.Alpha1,
            0x44 => GsRegisterMask.Dimx,
            0x45 => GsRegisterMask.Dthe,
            0x47 => GsRegisterMask.Test1,
            0x4A => GsRegisterMask.Fba1,
            0x3B => GsRegisterMask.Texa,
            0x4C => GsRegisterMask.Frame1,
            0x1A => GsRegisterMask.Prmodecont,
            0x1B => GsRegisterMask.Prmode,
            0x4E => GsRegisterMask.Zbuf1,
            _ => GsRegisterMask.None
        };
        switch (register)
        {
            case 0x00: context.Prim = value; break;
            case 0x06: context.Tex0 = value; break;
            case 0x14: context.Tex1 = value; break;
            case 0x34: context.MipTbp1 = value; break;
            case 0x36: context.MipTbp2 = value; break;
            case 0x08: context.Clamp1 = value; break;
            case 0x42: context.Alpha1 = value; break;
            case 0x44: context.Dimx = value; break;
            case 0x45: context.Dthe = value; break;
            case 0x47: context.Test1 = value; break;
            case 0x4A: context.Fba1 = value; break;
            case 0x3B: context.Texa = value; break;
            case 0x4C: context.Frame1 = value; break;
            case 0x1A: context.Prmodecont = value; break;
            case 0x1B: context.Prmode = value; break;
            case 0x4E: context.Zbuf1 = value; break;
        }
        context.Present |= present;
    }

    /// <summary>Reads PRE only from a complete packed, single A+D-register GIF setup tag.</summary>
    internal static bool TryReadGifPrim(ReadOnlySpan<byte> tag, int registerCount, out ulong prim)
    {
        prim = 0;
        if (!IsPackedAdTag(tag, registerCount))
        {
            return false;
        }
        var low = BinaryPrimitives.ReadUInt64LittleEndian(tag);
        if ((low & (1UL << 46)) == 0)
        {
            return false;
        }
        prim = (low >> 47) & 0x7FF;
        return true;
    }

    /// <summary>Recognizes a complete packed single-register A+D envelope independently of PRE.</summary>
    internal static bool IsPackedAdTag(ReadOnlySpan<byte> tag, int registerCount)
    {
        if (tag.Length < 16)
        {
            return false;
        }
        var low = BinaryPrimitives.ReadUInt64LittleEndian(tag);
        var descriptors = BinaryPrimitives.ReadUInt64LittleEndian(tag[8..]);
        // Retail THAW V4_32 setup tags repeat the V3_32 write count in the upper descriptor word.
        // The GS uses only the first descriptor for NREG=1. Require that exact form or a plain A+D tag.
        var repeatedCountDescriptor = ((ulong)(uint)registerCount << 32) | 0xE;
        return (low & 0x7FFF) == (uint)registerCount && ((low >> 58) & 3) == 0 &&
               ((low >> 60) & 15) == 1 && (descriptors == 0xE || descriptors == repeatedCountDescriptor);
    }
}
