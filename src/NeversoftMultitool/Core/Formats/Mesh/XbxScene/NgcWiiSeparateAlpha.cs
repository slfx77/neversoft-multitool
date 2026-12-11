// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Side-chain coverage of a Wii GX draw with two verified TEV stages and shared TEX0.</summary>
internal readonly record struct NgcWiiSeparateAlpha(
    uint TextureOrdinal, int Channel, bool MultiplyVertexAlpha, byte Cutoff, bool Blend, bool DepthWrite,
    bool CullFront, bool Clamp, float MipBias, int MaxMip)
{
    internal static bool TryRead(ReadOnlySpan<byte> program, ReadOnlySpan<byte> textures, uint ordinal,
        out NgcWiiSeparateAlpha binding)
    {
        binding = default;
        Span<uint> bp = stackalloc uint[256];
        if (!NgcWiiGxProgram.ReadBlend(program, bp, 1) || bp[0x28] != 0x040041 || bp[0xC0] != 0x18FAEF ||
            bp[0xC2] != 0x18F80F || bp[0] is not (0x0411 or 0x8411) || bp[0x40] is not (7 or 0x17) ||
            bp[0x12] != 0 || bp[0x13] != 0 || bp[0xE0] != 0x8800FF || bp[0xE1] != 0x8FF0FF ||
            bp[0xF6] != 0xC0 || bp[0xF7..0xFE].ContainsAnyExcept(uint.MaxValue))
        {
            return false;
        }

        var greenBlend = bp[0xC1] == 0x089FF4 && bp[0xC3] == 0x08E2F0 && bp[0x41] == 0x0004AD;
        var blueOpaque = bp[0xC1] == 0x089FF8 && bp[0xC3] == 0x081FF0 && bp[0x41] == 0x00012C;
        var cutoff = (byte)bp[0xF3];
        if ((!greenBlend && !blueOpaque) || bp[0xF3] != (0x360000u | (uint)(cutoff * 257)) ||
            (blueOpaque && cutoff != 0) ||
            !ReadSamplers(textures, bp[0x40], out var mode, out var maxMip) || mode is not (0x0000B5 or 0x01C0B0))
        {
            return false;
        }

        var clamp = mode == 0x01C0B0;
        binding = new NgcWiiSeparateAlpha(ordinal, greenBlend ? 1 : 2, greenBlend, cutoff, greenBlend,
            bp[0x40] == 0x17, bp[0] == 0x8411, clamp, clamp ? -1f : 0f, maxMip);
        return true;
    }

    private static bool ReadSamplers(ReadOnlySpan<byte> data, uint depth, out uint mode, out int maxMip)
    {
        mode = 0;
        maxMip = 0;
        ReadOnlySpan<byte> registers = [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31,
            0x81, 0x85, 0x89, 0x8D, 0x91, 0x95, 0x40];
        Span<uint> values = stackalloc uint[15];
        if (!NgcWiiGxProgram.ReadTextureRegisters(data, registers, values))
        {
            return false;
        }

        var image = values[2];
        var lod = values[1];
        if (!values[..3].SequenceEqual(values[8..11]) || (image >> 20) != 6 || values[14] != depth ||
            !NgcWiiGxProgram.MatchesSize(image, values[6], values[7]) ||
            (lod & 0xFF0FFF) != 0)
        {
            return false;
        }

        mode = values[0];
        maxMip = (int)(lod >> 12);
        return true;
    }
}
