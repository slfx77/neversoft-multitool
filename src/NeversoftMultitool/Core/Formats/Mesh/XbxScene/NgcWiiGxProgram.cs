// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal static class NgcWiiGxProgram
{
    internal static bool ReadBlend(ReadOnlySpan<byte> data, Span<uint> bp, int uvCount, int scrolledUv = -1,
        bool indirectBasis = false)
    {
        bp.Fill(uint.MaxValue);
        Span<uint> generators = stackalloc uint[4];
        Span<uint> postMatrices = stackalloc uint[4];
        generators.Clear();
        postMatrices.Clear();
        uint generatorCount = 0, colorCount = 0, textureMatrixCp = 0, textureMatrixXf = 0;
        uint textureMatrixUpperCp = 0, textureMatrixUpperXf = 0;
        var lastKselRegister = uvCount == 4 ? 0xFA : 0xF5 + uvCount;
        var mask = 0xFFFFFFu;
        for (var offset = 0; offset < data.Length;)
        {
            var command = data[offset..];
            switch (command[0])
            {
                case 0:
                    offset++;
                    break;
                case 0x61 when command.Length >= 5:
                    var word = BinaryPrimitives.ReadUInt32BigEndian(command[1..]) & 0xFFFFFF;
                    var bpRegister = command[1];
                    if (bpRegister == 0xFE)
                    {
                        mask = word;
                    }
                    else
                    {
                        // KSEL updates must leave the retail global swap-table nibble intact.
                        var ksel = bpRegister >= 0xF6 && bpRegister <= lastKselRegister;
                        if (mask != (ksel ? 0xFFFFF0u : 0xFFFFFFu))
                        {
                            return false;
                        }
                        bp[bpRegister] = word & mask;
                        mask = 0xFFFFFF;
                    }
                    offset += 5;
                    break;
                case 0x08 when command.Length >= 6:
                    if (command[1] == 0x30)
                    {
                        textureMatrixCp = BinaryPrimitives.ReadUInt32BigEndian(command[2..]);
                    }
                    else if (command[1] == 0x40)
                    {
                        textureMatrixUpperCp = BinaryPrimitives.ReadUInt32BigEndian(command[2..]);
                    }
                    else if (uvCount == 4)
                    {
                        return false;
                    }
                    offset += 6;
                    break;
                case 0x10 when command.Length >= 5:
                    var count = BinaryPrimitives.ReadUInt16BigEndian(command[1..]) + 1;
                    var register = BinaryPrimitives.ReadUInt16BigEndian(command[3..]);
                    var size = 5 + count * 4;
                    if (size > command.Length)
                    {
                        return false;
                    }
                    for (var i = 0; i < count; i++)
                    {
                        var value = BinaryPrimitives.ReadUInt32BigEndian(command[(5 + i * 4)..]);
                        var xfRegister = register + i;
                        switch (xfRegister)
                        {
                            case 0x1009: colorCount = value; break;
                            case 0x1018: textureMatrixXf = value; break;
                            case 0x1019: textureMatrixUpperXf = value; break;
                            case >= 0x1040 and <= 0x1043: generators[xfRegister - 0x1040] = value; break;
                            case >= 0x1050 and <= 0x1053: postMatrices[xfRegister - 0x1050] = value; break;
                            case 0x103F: generatorCount = value; break;
                            default:
                                if (uvCount == 4)
                                {
                                    return false;
                                }
                                break;
                        }
                    }
                    offset += size;
                    break;
                default:
                    return false;
            }
        }

        if (mask != 0xFFFFFF || generatorCount != uvCount)
        {
            return false;
        }

        if (uvCount == 4 && (colorCount != 1 || textureMatrixCp != textureMatrixXf ||
                            (textureMatrixCp & 0x3F) != 0 || textureMatrixUpperCp != 0xF3CF3C ||
                            textureMatrixUpperXf != textureMatrixUpperCp))
        {
            return false;
        }

        ReadOnlySpan<uint> basisGenerators = [0x5280, 0x5184, 0x5204, 0x5084];
        ReadOnlySpan<uint> basisMatrices = [60, 33, 33, 30];
        for (var i = 0; i < uvCount; i++)
        {
            var shift = 6 * (i + 1);
            // Bump programs select raw TEX0, tangent, binormal and normal. Other programs select raw S/T.
            var matrix = indirectBasis ? basisMatrices[i] : i == scrolledUv ? 30u : 60u;
            var generator = indirectBasis ? basisGenerators[i] : 0x5280u + (uint)(i * 0x80);
            if (generators[i] != generator || postMatrices[i] != 0x3D ||
                ((textureMatrixCp >> shift) & 0x3F) != matrix || ((textureMatrixXf >> shift) & 0x3F) != matrix)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool ReadTextureRegisters(ReadOnlySpan<byte> data, ReadOnlySpan<byte> registers, Span<uint> values)
    {
        const int commandBytes = 5;
        var commandLength = registers.Length * commandBytes;
        if (data.Length < commandLength || data[commandLength..].ContainsAnyExcept((byte)0))
        {
            return false;
        }
        for (var i = 0; i < registers.Length; i++)
        {
            var command = data[(i * commandBytes)..];
            if (command[0] != 0x61 || command[1] != registers[i])
            {
                return false;
            }
            values[i] = BinaryPrimitives.ReadUInt32BigEndian(command[1..]) & 0xFFFFFF;
        }

        return true;
    }

    internal static bool MatchesSize(uint image, uint scaleS, uint scaleT) =>
        (scaleS & 0xFFFF) == (image & 0x3FF) && (scaleT & 0xFFFF) == ((image >> 10) & 0x3FF);
}
