// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads a qualified StringW in complete big-endian UTF-16 code units within the declared QB extent.</summary>
internal static class QbPs3WideString
{
    internal static (string Text, long End) Read(BorrowedBinaryReader reader, long start, long limit)
    {
        var text = new StringBuilder();
        const int unitsPerRead = 256;
        Span<byte> bytes = stackalloc byte[unitsPerRead * sizeof(char)];
        Span<char> characters = stackalloc char[unitsPerRead];
        for (var pos = start; pos + sizeof(char) <= limit;)
        {
            var units = (int)Math.Min(characters.Length, (limit - pos) / sizeof(char));
            reader.Read(pos, bytes[..(units * sizeof(char))]);
            for (var i = 0; i < units; i++)
            {
                var character = (char)BinaryPrimitives.ReadUInt16BigEndian(bytes[(i * sizeof(char))..]);
                if (character == '\0')
                {
                    text.Append(characters[..i]);
                    return (text.ToString(), pos + (i + 1) * sizeof(char));
                }
                characters[i] = character;
            }
            text.Append(characters[..units]);
            pos += units * sizeof(char);
        }
        throw new InvalidDataException($"Unterminated UTF-16BE StringW at 0x{start:X} before parse limit 0x{limit:X}");
    }
}
