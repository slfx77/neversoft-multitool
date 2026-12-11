// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal readonly record struct NgcWiiLayer(uint TextureOrdinal, int Width, int Height, byte Format,
    bool UsesSeparateGreen, bool Clamp, float LodBias, int MaxMip);

/// <summary>Four ordered GX texture layers with source-alpha additive blending and a scrolled UV1.</summary>
internal sealed record NgcWiiFourLayer(IReadOnlyList<NgcWiiLayer> Layers, float UVelocity)
{
    private const int PassSize = 44;
    private const int WibbleSize = 32;
    private const int LayerCount = 4;

    internal static bool TryRead(ReadOnlySpan<byte> material, ReadOnlySpan<byte> directory,
        ReadOnlySpan<byte> program, ReadOnlySpan<byte> textures, ReadOnlySpan<byte> passes,
        ReadOnlySpan<byte> wibbles, [NotNullWhen(true)] out NgcWiiFourLayer? binding)
    {
        binding = null;
        // One variant uses separate green for the base and both RGBA8 layers; the other uses it only for pass 2.
        var threeSidePlanes = textures.Length == 0x100;
        ReadOnlySpan<byte> patches = threeSidePlanes
            ? [0, 0, 0, 0x46, 0, 0x6E, 0, 0xB4, 0, 0x29, 0xFF, 0xFF, 0, 0x97, 0, 0xDD]
            : [0, 0, 0, 0x28, 0, 0x50, 0, 0x96, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0x79, 0xFF, 0xFF];
        Span<uint> ordinals = stackalloc uint[LayerCount];
        if (textures.Length is not (0x100 or 0xE0) || program.Length != 0x1C0 ||
            !directory[8..24].SequenceEqual(patches) || directory[24..].ContainsAnyExcept((byte)0xFF) ||
            BinaryPrimitives.ReadUInt32BigEndian(material[4..]) != 0x04000400 ||
            BinaryPrimitives.ReadUInt32BigEndian(material[8..]) != 0x447A0000 ||
            BinaryPrimitives.ReadUInt32BigEndian(material[16..]) != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(material[20..]) != 0x000000FF ||
            BinaryPrimitives.ReadUInt16BigEndian(material[30..]) != 0 ||
            !ReadPasses(passes, wibbles, ordinals, out var uVelocity) || !ReadProgram(program, threeSidePlanes))
        {
            return false;
        }

        var layers = new NgcWiiLayer[LayerCount];
        if (!ReadSamplers(textures, ordinals, threeSidePlanes, layers))
        {
            return false;
        }
        binding = new NgcWiiFourLayer(layers, uVelocity);
        return true;
    }

    private static bool ReadPasses(ReadOnlySpan<byte> passes, ReadOnlySpan<byte> wibbles, Span<uint> ordinals,
        out float uVelocity)
    {
        uVelocity = 0;
        ReadOnlySpan<uint> flags = [0x00090180, 0x000D0580, 0x00690580, 0x00690580];
        ReadOnlySpan<uint> lod = [0x03FD3000, 0x00003000, 0xFC003000, 0x03FD3000];
        ReadOnlySpan<byte> staticTail = [0x30, 0, 0x41, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0xFF, 0xFF];
        for (var i = 0; i < LayerCount; i++)
        {
            var pass = passes.Slice(i * PassSize, PassSize);
            var ordinal = BinaryPrimitives.ReadUInt32BigEndian(pass);
            var wibbleIndex = BinaryPrimitives.ReadUInt16BigEndian(pass[8..]);
            if (ordinal == uint.MaxValue || BinaryPrimitives.ReadUInt32BigEndian(pass[4..]) != flags[i] ||
                BinaryPrimitives.ReadUInt16BigEndian(pass[10..]) != 2 ||
                BinaryPrimitives.ReadUInt32BigEndian(pass[12..]) != (i == 0 ? 0x42C1CCFFu : uint.MaxValue) ||
                BinaryPrimitives.ReadUInt32BigEndian(pass[16..]) != lod[i] ||
                !pass[20..].SequenceEqual(staticTail) || (i != 1 && wibbleIndex != ushort.MaxValue))
            {
                return false;
            }

            if (i == 1 && !ReadScroll(wibbles, wibbleIndex, out uVelocity))
            {
                return false;
            }
            ordinals[i] = ordinal + 1;
        }
        return true;
    }

    private static bool ReadScroll(ReadOnlySpan<byte> wibbles, int index, out float uVelocity)
    {
        uVelocity = 0;
        if (index >= wibbles.Length / WibbleSize)
        {
            return false;
        }

        // Retail Submit reads eight BE floats at this slot; only U velocity is nonzero.
        var coefficients = wibbles.Slice(index * WibbleSize, WibbleSize);
        if (BinaryPrimitives.ReadUInt32BigEndian(coefficients) != 0xBF800000 ||
            coefficients[4..].ContainsAnyExcept((byte)0))
        {
            return false;
        }
        uVelocity = BinaryPrimitives.ReadSingleBigEndian(coefficients);
        return true;
    }

    private static bool ReadProgram(ReadOnlySpan<byte> program, bool threeSidePlanes)
    {
        Span<uint> bp = stackalloc uint[256];
        ReadOnlySpan<uint> orders = threeSidePlanes
            ? [0x040041, 0x04A000, 0x054380, 0x380053, 0x05D05E, 0x05B380]
            : [0x040000, 0x049000, 0x053380, 0x380052, 0x05C000, 0x05B380];
        ReadOnlySpan<uint> tev = threeSidePlanes
            ? [0x18FAEF, 0x089FF4, 0x18F80F, 0x08E2F0, 0x58FAEF, 0x48F770, 0x58F82F, 0x48F2F0, 0x08023F,
               0x08FF80, 0x98FAEF, 0x889FF4, 0x98F84F, 0x88EAF0, 0x08045F, 0x08FF80, 0xD8FAEF, 0xC89FF4,
               0xD8F86F, 0xC8EEF0, 0x08067F, 0x08FF80]
            : [0x18FAEF, 0x08F770, 0x18F80F, 0x08F2F0, 0x58FAEF, 0x48F770, 0x58F82F, 0x48F2F0, 0x08023F,
               0x08FF80, 0x98FAEF, 0x889FF4, 0x98F84F, 0x88EAF0, 0x08045F, 0x08FF80, 0xD8FAEF, 0xC8F770,
               0xD8F86F, 0xC8F2F0, 0x08067F, 0x08FF80];
        ReadOnlySpan<uint> konst = [0x880042, 0x8C10CC, 0x8800FF, 0x8FF0FF, 0x8800FF, 0x8FF0FF, 0x8800FF, 0x8FF0FF];
        return NgcWiiGxProgram.ReadBlend(program, bp, LayerCount, scrolledUv: 1) &&
               bp[0] == 0xA814 && bp[0x40] == 0x17 && bp[0x41] == 0x042D && bp[0xF3] == 0x360000 &&
               bp[0x27] is (0x6102C1 or 0x610301 or 0x610201) && !bp[0x10..0x20].ContainsAnyExcept(0u) &&
               bp[0x28..0x2E].SequenceEqual(orders) && bp[0xC0..0xD6].SequenceEqual(tev) &&
               bp[0xE0..0xE8].SequenceEqual(konst) && bp[0xF6] == 0xC0 && bp[0xF7] == 0xD0 &&
               bp[0xF8] == 0x038000 && bp[0xF9] == uint.MaxValue && bp[0xFA] == 0xF0 &&
               !bp[0xFB..0xFE].ContainsAnyExcept(uint.MaxValue) && HasOnlyDeclaredRegisters(bp);
    }

    private static bool HasOnlyDeclaredRegisters(ReadOnlySpan<uint> bp)
    {
        for (var i = 0; i < bp.Length; i++)
        {
            if (bp[i] != uint.MaxValue && i is not (0 or 0x40 or 0x41 or 0xF3 or >= 0x10 and < 0x20 or
                    >= 0x27 and < 0x2E or >= 0xC0 and < 0xD6 or >= 0xE0 and < 0xE8 or >= 0xF6 and <= 0xFA))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ReadSamplers(ReadOnlySpan<byte> textures, ReadOnlySpan<uint> ordinals,
        bool threeSidePlanes, Span<NgcWiiLayer> layers)
    {
        ReadOnlySpan<byte> registers = threeSidePlanes
            ? [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31, 0x81, 0x85, 0x89, 0x8D, 0x91, 0x95,
               0x82, 0x86, 0x8A, 0x8E, 0x92, 0x96, 0x32, 0x33, 0x83, 0x87, 0x8B, 0x8F, 0x93, 0x97, 0x34, 0x35,
               0xA0, 0xA4, 0xA8, 0xAC, 0xB0, 0xB4, 0xA1, 0xA5, 0xA9, 0xAD, 0xB1, 0xB5, 0x36, 0x37,
               0xA2, 0xA6, 0xAA, 0xAE, 0xB2, 0xB6, 0x40]
            : [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31, 0x81, 0x85, 0x89, 0x8D, 0x91, 0x95, 0x32, 0x33,
               0x82, 0x86, 0x8A, 0x8E, 0x92, 0x96, 0x34, 0x35, 0x83, 0x87, 0x8B, 0x8F, 0x93, 0x97,
               0xA0, 0xA4, 0xA8, 0xAC, 0xB0, 0xB4, 0x36, 0x37, 0x40];
        Span<uint> values = stackalloc uint[51];
        if (!NgcWiiGxProgram.ReadTextureRegisters(textures, registers, values) || values[registers.Length - 1] != 0x17)
        {
            return false;
        }

        ReadOnlySpan<int> colorRegisters = threeSidePlanes ? [0, 14, 22, 36] : [0, 8, 16, 30];
        ReadOnlySpan<int> sideRegisters = threeSidePlanes ? [8, -1, 30, 44] : [-1, -1, 24, -1];
        ReadOnlySpan<uint> mode0 = [0x00FEB5, 0x0000B5, 0x0100B0, 0x00FEB0];
        ReadOnlySpan<byte> formats = [14, 14, 6, 6];
        for (var i = 0; i < layers.Length; i++)
        {
            var color = colorRegisters[i];
            var side = sideRegisters[i];
            var mode = values[color];
            var mip = values[color + 1];
            var image = values[color + 2];
            if (mode != mode0[i] || mip != (i == 2 ? 0x2000u : 0u) || (image >> 20) != formats[i] ||
                !NgcWiiGxProgram.MatchesSize(image, values[color + 6], values[color + 7]) ||
                (side >= 0 && !values.Slice(color, 3).SequenceEqual(values.Slice(side, 3))))
            {
                return false;
            }

            var bias = unchecked((sbyte)(mode >> 9)) / 32f;
            layers[i] = new NgcWiiLayer(ordinals[i], (int)(image & 0x3FF) + 1, (int)((image >> 10) & 0x3FF) + 1,
                formats[i], side >= 0, (mode & 0xF) == 0, bias, (int)(mip >> 12));
        }
        return true;
    }
}
