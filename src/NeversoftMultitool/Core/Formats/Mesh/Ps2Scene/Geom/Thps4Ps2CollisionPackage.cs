using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Reads only the single-entry compressed PRE v2 collision packages selected
///     by THPS4 PS2's shipping level manifest. Ownership and COL geometry validation
///     belong to the caller; this does not widen the general PRE/LZSS readers.
/// </summary>
internal static class Thps4Ps2CollisionPackage
{
    private const int NameOffset = 24;
    private const int RingSize = 4096;
    private const int InitialWritePosition = RingSize - 18;

    internal static byte[] Read(
        ReadOnlySpan<byte> package,
        string expectedEntryPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var expected = NormalizeEntryPath(expectedEntryPath);
        if (package.Length < NameOffset
            || BinaryPrimitives.ReadUInt32LittleEndian(package) != (uint)package.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(package[4..]) != 0xABCD0002
            || BinaryPrimitives.ReadInt32LittleEndian(package[8..]) != 1)
        {
            throw Invalid("expected an exact single-entry PRE v2 container");
        }

        var expandedSize = BinaryPrimitives.ReadInt32LittleEndian(package[12..]);
        var compressedSize = BinaryPrimitives.ReadInt32LittleEndian(package[16..]);
        var nameSize = BinaryPrimitives.ReadInt16LittleEndian(package[20..]);
        if (expandedSize <= 0 || expandedSize > Array.MaxLength || compressedSize <= 0
            || nameSize <= 0 || (nameSize & 3) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(package[22..]) != 0)
        {
            throw Invalid("unproved entry size, name alignment, or reserved word");
        }

        var dataOffset = NameOffset + nameSize;
        var paddedDataSize = (compressedSize + 3L) & ~3L;
        if (dataOffset > package.Length || dataOffset + paddedDataSize != package.Length)
        {
            throw Invalid("name or padded compressed data does not end at the declared EOF");
        }

        var nameBytes = package.Slice(NameOffset, nameSize);
        var terminator = nameBytes.IndexOf((byte)0);
        if (terminator <= 0 || ((terminator + 4) & ~3) != nameSize)
        {
            throw Invalid("name must have its exact NUL-terminated, four-byte-padded extent");
        }

        RequireZero(nameBytes[terminator..], "name padding");
        foreach (var value in nameBytes[..terminator])
        {
            if (value > 0x7F)
            {
                throw Invalid("entry name must be literal ASCII");
            }
        }

        var actual = NormalizeEntryPath(Encoding.ASCII.GetString(nameBytes[..terminator]));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("entry name does not match the manifest-selected collision owner");
        }

        RequireZero(package[(dataOffset + compressedSize)..], "data padding");

        // A two-byte match emits at most 18 bytes; flags only lower this bound.
        // Then count every complete token before allocating the declared output.
        // Neither a tiny forged header nor a clipped final match can request an
        // unchecked large allocation. No arbitrary corpus-size cap is imposed.
        if (expandedSize > 9L * compressedSize)
        {
            throw Invalid("declared expansion cannot fit the compressed token budget");
        }

        var compressed = package.Slice(dataOffset, compressedSize);
        WalkLzss(compressed, Span<byte>.Empty, expandedSize, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var output = new byte[expandedSize];
        WalkLzss(compressed, output, expandedSize, cancellationToken);
        return output;
    }

    private static string NormalizeEntryPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Any(static character => character > 0x7F))
        {
            throw Invalid("missing or non-ASCII expected or stored entry path");
        }

        var normalized = path.Replace('\\', '/');
        var parts = normalized.Split('/');
        if (parts.Length != 3 || !parts[0].Equals("Levels", StringComparison.OrdinalIgnoreCase)
                              || parts[1].Length == 0
                              || !parts[1].All(static character =>
                                  char.IsAsciiLetterOrDigit(character) || character == '_')
                              || !parts[2].Equals(parts[1] + ".col.ps2", StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("entry path must be literal Levels/owner/owner.col.ps2");
        }

        return normalized;
    }

    private static void RequireZero(ReadOnlySpan<byte> bytes, string context)
    {
        foreach (var value in bytes)
        {
            if (value != 0)
            {
                throw Invalid($"nonzero {context}");
            }
        }
    }

    private static void WalkLzss(
        ReadOnlySpan<byte> input,
        Span<byte> output,
        int expandedSize,
        CancellationToken cancellationToken)
    {
        // Core/compress.cpp initializes only [0, 4078) to spaces. The final
        // 18 ring bytes are not reset between native calls. Reject references
        // to those bytes before this stream writes them, rather than inventing
        // zero initialization. None of the 15 authored packages needs that state.
        Span<byte> ring = stackalloc byte[RingSize];
        ring[..InitialWritePosition].Fill(0x20);
        var materialize = !output.IsEmpty;
        var inputPosition = 0;
        var outputPosition = 0;
        var writePosition = InitialWritePosition;
        var flags = 0;
        var flagsRemaining = 0;
        while (outputPosition < expandedSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (flagsRemaining == 0)
            {
                if (inputPosition >= input.Length)
                {
                    throw Invalid("LZSS stream ended before its next flag byte");
                }

                flags = input[inputPosition++];
                flagsRemaining = 8;
            }

            var literal = (flags & 1) != 0;
            flags >>= 1;
            flagsRemaining--;
            if (literal)
            {
                if (inputPosition >= input.Length)
                {
                    throw Invalid("LZSS literal is truncated");
                }

                var value = input[inputPosition++];
                if (materialize)
                {
                    output[outputPosition] = value;
                    ring[writePosition] = value;
                }

                outputPosition++;
                writePosition = (writePosition + 1) & (RingSize - 1);
                continue;
            }

            if (input.Length - inputPosition < 2)
            {
                throw Invalid("LZSS back-reference is truncated");
            }

            var low = input[inputPosition++];
            var packed = input[inputPosition++];
            var readPosition = low | ((packed & 0xF0) << 4);
            var length = (packed & 0x0F) + 3;
            if (length > expandedSize - outputPosition)
            {
                throw Invalid("LZSS final back-reference would overrun the declared output");
            }

            for (var index = 0; index < length; index++)
            {
                var source = (readPosition + index) & (RingSize - 1);
                if (source >= InitialWritePosition && outputPosition <= source - InitialWritePosition)
                {
                    throw Invalid("LZSS back-reference needs unwritten native ring state");
                }

                if (materialize)
                {
                    var value = ring[source];
                    output[outputPosition] = value;
                    ring[writePosition] = value;
                }

                outputPosition++;
                writePosition = (writePosition + 1) & (RingSize - 1);
            }
        }

        if (inputPosition != input.Length)
        {
            throw Invalid("LZSS stream has trailing compressed bytes");
        }
        // The retained encoder zeroes unused bits; every shipped collision PRE
        // has this same terminal profile. A final partial flag group is valid.
        if (flags != 0)
        {
            throw Invalid("LZSS final flag group has nonzero unused bits");
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"THPS4 PS2 collision PRE: {reason}.");
    }
}
