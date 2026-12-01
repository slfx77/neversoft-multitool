// SPDX-License-Identifier: 0BSD
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Reads the named character sections of the retail Spider-Man PS1 bio table.</summary>
internal static class PsxSpiderManCharacterBio
{
    internal const string FileName = "charbio.dat";
    private const int MaximumBytes = 32 * 1024;
    private const byte Section = 0x01;
    private const byte Style = 0x02;
    private const byte End = 0xFF;

    /// <summary>The original model identifier and the authored display name.</summary>
    internal sealed record Entry(string Id, string Name);

    internal static IReadOnlyList<Entry> Read(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = source.OpenRead(token);
        var length = stream.Length;
        if (length is <= 0 or > MaximumBytes)
        {
            throw InvalidBio(0);
        }
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return Parse(bytes, token);
    }

    internal static IReadOnlyList<Entry> Parse(ReadOnlySpan<byte> data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is <= 0 or > MaximumBytes)
        {
            throw InvalidBio(0);
        }

        var characters = new List<Entry>();
        var modelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        var readingCostumes = false;
        while (position < data.Length && data[position] == Section)
        {
            token.ThrowIfCancellationRequested();
            var sectionOffset = position++;
            var section = ReadLiteral(data, ref position);
            if (section.SequenceEqual("spider-man"u8))
            {
                // The runtime table puts the outfit bios after the character records.
                // The outfit labels alone do not identify their geometry.
                if (readingCostumes)
                {
                    throw InvalidBio(sectionOffset);
                }
                readingCostumes = true;
            }
            else if (!readingCostumes)
            {
                var id = Encoding.ASCII.GetString(section);
                if (id.Length > 8 || !id.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
                    !modelIds.Add(id))
                {
                    throw InvalidBio(sectionOffset);
                }
                var label = ReadStyledLiteral(data, ref position);
                if (!label.SequenceEqual("Name:"u8) && !label.SequenceEqual("ID:"u8))
                {
                    throw InvalidBio(sectionOffset);
                }
                var name = Encoding.ASCII.GetString(ReadStyledLiteral(data, ref position));
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw InvalidBio(sectionOffset);
                }
                characters.Add(new Entry(id, name));
            }

            while (position < data.Length && data[position] is not (Section or End))
            {
                SkipStyles(data, ref position);
                _ = ReadLiteral(data, ref position);
            }
        }
        if (characters.Count == 0 || !readingCostumes || position != data.Length - 1 || data[position] != End)
        {
            throw InvalidBio(position);
        }
        return characters;
    }

    private static ReadOnlySpan<byte> ReadStyledLiteral(ReadOnlySpan<byte> data, scoped ref int position)
    {
        if (position >= data.Length || data[position] != Style)
        {
            throw InvalidBio(position);
        }
        SkipStyles(data, ref position);
        return ReadLiteral(data, ref position);
    }

    private static void SkipStyles(ReadOnlySpan<byte> data, ref int position)
    {
        // Each style has three raw bytes. The original Black Cat bio stacks two styles.
        while (position < data.Length && data[position] == Style)
        {
            if (data.Length - position < 4)
            {
                throw InvalidBio(position);
            }
            position += 4;
        }
    }

    private static ReadOnlySpan<byte> ReadLiteral(ReadOnlySpan<byte> data, scoped ref int position)
    {
        var remaining = data[position..];
        var length = remaining.IndexOf((byte)0);
        if (length <= 0 || remaining[..length].ContainsAnyExceptInRange((byte)' ', (byte)'~'))
        {
            throw InvalidBio(position);
        }
        position += length + 1;
        return remaining[..length];
    }

    private static InvalidDataException InvalidBio(int offset) =>
        new($"Invalid Spider-Man PS1 character bio at offset 0x{offset:X}.");
}
