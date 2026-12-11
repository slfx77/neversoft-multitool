// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal readonly record struct NgcWiiIndirectSampler(uint TextureOrdinal, int Width, int Height, byte Format,
    uint Mode0, uint Mode1);

/// <summary>The static GX state of the one-pass opaque indirect diffuse and specular program.</summary>
/// <remarks>Scale S/T and the matrix exponent are packed GX fields. Runtime matrices and map 7 are external inputs.</remarks>
internal sealed record NgcWiiIndirectMaterial(NgcWiiIndirectSampler Base, NgcWiiIndirectSampler Auxiliary,
    int IndirectScaleS, int IndirectScaleT, int MatrixScale)
{
    internal static bool TryRead(ReadOnlySpan<byte> material, ReadOnlySpan<byte> directory,
        ReadOnlySpan<byte> program, ReadOnlySpan<byte> textures, ReadOnlySpan<byte> pass,
        [NotNullWhen(true)] out NgcWiiIndirectMaterial? binding)
    {
        binding = null;
        ReadOnlySpan<byte> passState = [0xFF, 0xFF, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0x30, 0, 0x30, 0, 0x41, 0,
            0, 1, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF];
        var baseOrdinal = BinaryPrimitives.ReadUInt32BigEndian(pass);
        var auxiliaryOrdinal = BinaryPrimitives.ReadUInt32BigEndian(pass[36..]);
        if (baseOrdinal == uint.MaxValue || auxiliaryOrdinal == uint.MaxValue || baseOrdinal == auxiliaryOrdinal ||
            program.Length != 0x180 || textures.Length != 0x60 ||
            BinaryPrimitives.ReadUInt32BigEndian(material[4..]) != 0x01000000 ||
            BinaryPrimitives.ReadUInt32BigEndian(material[8..]) != 0 ||
            BinaryPrimitives.ReadUInt64BigEndian(material[16..]) != 0xFF ||
            BinaryPrimitives.ReadUInt16BigEndian(material[30..]) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(directory[8..]) != 0 ||
            directory[10..24].ContainsAnyExcept((byte)0xFF) ||
            BinaryPrimitives.ReadUInt16BigEndian(directory[24..]) != 0x28 ||
            directory[26..].ContainsAnyExcept((byte)0xFF) ||
            BinaryPrimitives.ReadUInt32BigEndian(pass[4..]) != 0x06810080 ||
            !pass[8..36].SequenceEqual(passState) || BinaryPrimitives.ReadUInt32BigEndian(pass[40..]) != 1 ||
            !ReadProgram(program, out var scale, out var matrixScale) ||
            !ReadSamplers(textures, baseOrdinal + 1, auxiliaryOrdinal + 1, out var diffuse, out var auxiliary))
        {
            return false;
        }

        binding = new NgcWiiIndirectMaterial(diffuse, auxiliary, (int)(scale & 0xF), (int)((scale >> 4) & 0xF), matrixScale);
        return true;
    }

    private static bool ReadProgram(ReadOnlySpan<byte> program, out uint scale, out int matrixScale)
    {
        scale = 0;
        matrixScale = 0;
        Span<uint> bp = stackalloc uint[256];
        ReadOnlySpan<uint> indirect = [0, 0, 0x06CA30, 0x16D230, 0x100000, 0x16C000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        ReadOnlySpan<uint> tev = [0x18FAEF, 0x08F770, 0x18F80F, 0x089FF0, 0x00FFF0, 0x00FF80,
            0x00FFF0, 0x00FF80, 0x08F08F, 0x08FF80, 0x08FE90, 0x08FF80];
        ReadOnlySpan<uint> konst = [0x8800FF, 0x8FF0FF, 0x819019, 0x819019];
        if (!NgcWiiGxProgram.ReadBlend(program, bp, 4, indirectBasis: true) ||
            bp[0] != 0x19414 || bp[0x40] != 0x17 || bp[0x41] != 0x12C || bp[0xF3] != 0x360000 ||
            bp[0x27] is not (0x610201 or 0x610301) || bp[0x28] != 0x040000 || bp[0x29] != 0x391389 ||
            bp[0x2A] != 0x3DF3DF || !bp[0x10..0x20].SequenceEqual(indirect) ||
            !bp[0xC0..0xCC].SequenceEqual(tev) || !bp[0xE0..0xE4].SequenceEqual(konst) ||
            bp[0xF6] != 0xC0 || bp[0xF8] != 0x034000 || !HasOnlyDeclaredRegisters(bp))
        {
            return false;
        }

        scale = bp[0x25];
        matrixScale = (bp[6], bp[7], bp[8]) switch
        {
            (0xC00200, 0xD00000, 0) => 15,
            (0x000200, 0x100000, 0x400000) => 16,
            (0x400200, 0x100000, 0x400000) => 17,
            _ => 0
        };
        return matrixScale != 0 && (scale == 0 || (scale == 0x11 && matrixScale == 15));
    }

    private static bool HasOnlyDeclaredRegisters(ReadOnlySpan<uint> bp)
    {
        for (var i = 0; i < bp.Length; i++)
        {
            if (bp[i] != uint.MaxValue && i is not (0 or 6 or 7 or 8 or 0x25 or 0x40 or 0x41 or 0xF3 or 0xF6 or 0xF8 or
                    >= 0x10 and < 0x20 or >= 0x27 and <= 0x2A or >= 0xC0 and < 0xCC or >= 0xE0 and < 0xE4))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ReadSamplers(ReadOnlySpan<byte> textures, uint baseOrdinal, uint auxiliaryOrdinal,
        out NgcWiiIndirectSampler diffuse, out NgcWiiIndirectSampler auxiliary)
    {
        diffuse = default;
        auxiliary = default;
        ReadOnlySpan<byte> registers = [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31,
            0x81, 0x85, 0x89, 0x8D, 0x91, 0x95, 0x32, 0x33, 0x34, 0x35, 0x40];
        Span<uint> values = stackalloc uint[19];
        if (!NgcWiiGxProgram.ReadTextureRegisters(textures, registers, values) ||
            values[0] != 0x01C0B5 || values[8] != 0x0020D5 ||
            values[1] is not (0x3000 or 0x4000 or 0x5000) || values[9] is not (0x3000 or 0x4000 or 0x5000) ||
            values[2] >> 20 != 14 || values[10] >> 20 != 3 ||
            !NgcWiiGxProgram.MatchesSize(values[2], values[6], values[7]) ||
            !NgcWiiGxProgram.MatchesSize(values[10], values[14], values[15]) ||
            !NgcWiiGxProgram.MatchesSize(values[10], values[16], values[17]) || values[18] != 0x17)
        {
            return false;
        }

        diffuse = Sampler(baseOrdinal, values[..3]);
        auxiliary = Sampler(auxiliaryOrdinal, values[8..11]);
        return true;
    }

    private static NgcWiiIndirectSampler Sampler(uint ordinal, ReadOnlySpan<uint> fields)
    {
        var image = fields[2];
        return new NgcWiiIndirectSampler(ordinal, (int)(image & 0x3FF) + 1, (int)((image >> 10) & 0x3FF) + 1,
            (byte)(image >> 20), fields[0], fields[1]);
    }
}
