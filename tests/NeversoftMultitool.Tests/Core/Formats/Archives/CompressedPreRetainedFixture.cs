using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors bounded PRE revision 2, 3 and 4 fixtures without production writers or decoders.</summary>
internal static class CompressedPreRetainedFixture
{
    /// <summary>Creates named raw or independently literal-compressed entries in their original order.</summary>
    /// <param name="revision">Two, three or four, controlling checksum and extended header fields.</param>
    /// <param name="entries">Exact names, decoded bytes and whether to add the literal LZSS wrapper.</param>
    /// <returns>A complete independently authored archive with four-byte field padding.</returns>
    internal static byte[] Simple(int revision, params (string Name, byte[] Payload, bool Compressed)[] entries) =>
        Build(revision, entries.Select((entry, index) =>
            (entry.Name, entry.Compressed ? Literals(entry.Payload) : entry.Payload,
                entry.Payload.Length, entry.Compressed, 0x12340001u + (uint)index)).ToArray());

    /// <summary>Creates entries with explicit encoded bytes and decoded lengths, including tolerated tails and malformed members.</summary>
    /// <param name="revision">Two, three or four; unsupported revisions are rejected before writing.</param>
    /// <param name="entries">Names, exact stored bytes, declared decoded lengths, compression markers and uninterpreted checksums.</param>
    /// <returns>The complete encoded archive; its payload declarations always fit its physical bytes.</returns>
    internal static byte[] Build(int revision,
        params (string Name, byte[] Stored, int OutputLength, bool Compressed, uint Checksum)[] entries)
    {
        if (revision is < 2 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(revision));
        }
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(0);
        writer.Write(0xABCD0000u | (uint)revision);
        writer.Write(entries.Length);
        if (revision == 4)
        {
            writer.Write(0xC0FFEE42u);
        }
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(entry.Name + "\0");
            var nameLength = checked((short)((name.Length + 3) & ~3));
            writer.Write(entry.OutputLength);
            writer.Write(entry.Compressed ? entry.Stored.Length : 0);
            writer.Write(nameLength);
            writer.Write((short)0);
            if (revision >= 3)
            {
                writer.Write(entry.Checksum);
            }
            writer.Write(name);
            writer.Write(new byte[nameLength - name.Length]);
            writer.Write(entry.Stored);
            writer.Write(new byte[(4 - entry.Stored.Length % 4) % 4]);
        }
        writer.Flush();
        output.Position = 0;
        writer.Write(checked((int)output.Length));
        writer.Flush();
        return output.ToArray();
    }

    /// <summary>Encodes independent literal groups without needing the production LZSS state machine.</summary>
    /// <param name="payload">The exact decoded bytes, limited by each caller's bounded fixture size.</param>
    /// <returns>One flag byte followed by at most eight literal bytes per group.</returns>
    internal static byte[] Literals(byte[] payload)
    {
        using var output = new MemoryStream();
        for (var index = 0; index < payload.Length; index += 8)
        {
            output.WriteByte(255);
            output.Write(payload, index, Math.Min(8, payload.Length - index));
        }
        return output.ToArray();
    }
}
