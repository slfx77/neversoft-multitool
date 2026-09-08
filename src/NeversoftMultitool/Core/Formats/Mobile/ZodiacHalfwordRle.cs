using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Type-0x50 halfword RLE, transcribed from Zodiac ARM routine 0x13E4.</summary>
public static class ZodiacHalfwordRle
{
    public static byte[] Decompress(ReadOnlySpan<byte> source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length < 4 || source[0] != 0x50)
        {
            throw new InvalidDataException("Missing Zodiac halfword-RLE header");
        }

        var size = (int)(BinaryPrimitives.ReadUInt32LittleEndian(source) >> 8);
        if (size == 0 || size % 2 != 0)
        {
            throw new InvalidDataException("Halfword-RLE output size must be positive and even");
        }

        var output = new byte[size];
        var read = 4;
        var written = 0;
        while (written < size)
        {
            token.ThrowIfCancellationRequested();
            if (read >= source.Length)
            {
                throw new InvalidDataException("Truncated halfword-RLE opcode");
            }

            var opcode = source[read++];
            var repeat = (opcode & 0x80) != 0;
            var count = repeat ? opcode & 0x7F : opcode + 1;
            var bytes = count * 2;
            var needed = repeat ? 2 : bytes;
            if (needed > source.Length - read || bytes > size - written)
            {
                throw new InvalidDataException("Truncated halfword-RLE operand or output overrun");
            }

            if (repeat)
            {
                for (var i = 0; i < count; i++)
                {
                    output[written++] = source[read];
                    output[written++] = source[read + 1];
                }
            }
            else
            {
                source.Slice(read, bytes).CopyTo(output.AsSpan(written));
                written += bytes;
            }

            read += needed;
        }

        // Texture-bank resources are word-aligned; real alignment bytes are not
        // necessarily zero and are deliberately not interpreted as opcodes.
        if (((read + 3L) & ~3L) != source.Length)
        {
            throw new InvalidDataException("Unexpected halfword-RLE trailing bytes");
        }

        return output;
    }
}
