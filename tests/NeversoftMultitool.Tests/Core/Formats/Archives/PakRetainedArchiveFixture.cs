using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors bounded raw and compression-wrapped PAK layouts independently of production parsing.</summary>
internal static class PakRetainedArchiveFixture
{
    /// <summary>The independently fixed native .qb type hash used by synthetic descriptors.</summary>
    internal const uint QbType = 0xA7F505C4;
    /// <summary>The native last sentinel used by ordinary raw tables.</summary>
    internal const uint Last = 0xB524565F;
    /// <summary>The alternate .last sentinel used by the wrapped Deflate fixture.</summary>
    internal const uint DotLast = 0x2CB3EF3B;

    /// <summary>Creates a named little-endian packet with its payloads resident after the complete table.</summary>
    /// <param name="entries">Original names and exact source-order payloads.</param>
    /// <returns>The complete raw PAK without a companion.</returns>
    internal static byte[] Little(params (string Name, byte[] Payload)[] entries) =>
        Stored(false, true, entries.Select(static entry => (entry.Name, QbType, 0u, entry.Payload)).ToArray());

    /// <summary>Creates two entries in LE, GC or Xenon layouts, including native decoded-space companion offsets.</summary>
    /// <param name="layout">Zero for LE resident, one for LE PAB, two for mixed GC, three for raw Xen, four/five for Deflate/LZSS Xen.</param>
    /// <param name="first">The first exact payload.</param>
    /// <param name="second">The second exact payload.</param>
    /// <param name="secondPhysicalOffset">Optional absolute second resident position, allowing a cache-separated late read.</param>
    /// <returns>Original primary and companion bytes, naming suffix and both resolved entry offsets.</returns>
    internal static (byte[] Primary, byte[]? Companion, string Name, long FirstOffset, long SecondOffset) Pair(
        int layout, byte[] first, byte[] second, int? secondPhysicalOffset = null)
    {
        if (layout is < 0 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(layout));
        }
        const int tableEnd = 2 * 192 + 32;
        var bigEndian = layout >= 2;
        var mixedGc = layout == 2;
        var separate = layout != 0;
        var firstPosition = tableEnd;
        var secondPosition = secondPhysicalOffset ?? tableEnd + first.Length;
        var primaryLength = layout switch
        {
            0 => secondPosition + second.Length,
            2 => tableEnd + first.Length,
            _ => tableEnd
        };
        var primary = new byte[primaryLength];
        WriteEntry(primary, 0, "assets/first.bin", QbType, (uint)firstPosition, (uint)first.Length,
            0xBADC0001, 0x12340001, 0x20u | (mixedGc ? 0x80000000u : 0u), bigEndian);
        var secondResolved = mixedGc ? 0 : secondPosition;
        WriteEntry(primary, 192, "assets/second.bin", QbType,
            checked((uint)(mixedGc ? secondResolved : secondResolved - 192)), (uint)second.Length,
            0xBADC0002, 0x12340002, 0x20, bigEndian);
        U32(primary, 384, layout == 4 ? DotLast : Last, bigEndian);
        byte[]? companion = null;
        if (separate)
        {
            companion = new byte[Math.Max(mixedGc ? second.Length : first.Length + second.Length, 96)];
            new Random(53).NextBytes(companion);
            if (mixedGc)
            {
                first.CopyTo(primary, tableEnd);
                second.CopyTo(companion, 0);
            }
            else
            {
                first.CopyTo(companion, 0);
                second.CopyTo(companion, first.Length);
            }
        }
        else
        {
            first.CopyTo(primary, firstPosition);
            second.CopyTo(primary, secondPosition);
        }
        if (layout == 4)
        {
            primary = Deflate(primary);
            companion = Deflate(companion!);
        }
        else if (layout == 5)
        {
            primary = LzssLiterals(primary);
            companion = LzssLiterals(companion!);
        }
        var name = layout switch
        {
            2 => "fixture.apk.ngc",
            3 or 4 or 5 => "fixture.pak.xen",
            _ => "fixture.pak.ps2"
        };
        return (primary, companion, name, firstPosition, secondResolved);
    }

    /// <summary>Writes compact or full raw resident records, including zero-byte placeholders and custom name hashes.</summary>
    /// <param name="bigEndian">Whether the table follows GameCube byte order and residency flags.</param>
    /// <param name="full">Whether descriptors contain full embedded names rather than generated names.</param>
    /// <param name="entries">Exact names, type/name hashes and source-order payloads.</param>
    /// <returns>The complete raw archive with header-relative offsets.</returns>
    internal static byte[] Stored(bool bigEndian, bool full,
        params (string Name, uint Type, uint NameKey, byte[] Payload)[] entries)
    {
        var headerSize = full ? 192 : 32;
        var payloadPosition = checked(headerSize * entries.Length + 32);
        var primary = new byte[payloadPosition + entries.Sum(static entry => entry.Payload.Length)];
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var header = headerSize * index;
            WriteEntry(primary, header, full ? entry.Name : null, entry.Type, (uint)(payloadPosition - header),
                (uint)entry.Payload.Length, 0xBADC0001u + (uint)index, entry.NameKey,
                (full ? 0x20u : 0u) | (bigEndian ? 0x80000000u : 0u), bigEndian);
            entry.Payload.CopyTo(primary, payloadPosition);
            payloadPosition += entry.Payload.Length;
        }
        U32(primary, headerSize * entries.Length, Last, bigEndian);
        return primary;
    }

    /// <summary>Writes one descriptor and its optional fixed 160-byte ASCII filename field.</summary>
    /// <param name="data">The owned synthetic carrier.</param>
    /// <param name="header">The descriptor's absolute position.</param>
    /// <param name="name">The embedded logical name, or null for compact records.</param>
    /// <param name="type">The native extension hash.</param>
    /// <param name="offset">The format-specific stored offset.</param>
    /// <param name="size">The declared payload size.</param>
    /// <param name="assetKey">The independently visible runtime asset checksum.</param>
    /// <param name="nameKey">The LE name checksum, shared by compact collision fixtures.</param>
    /// <param name="flags">The original full-entry and residency bits.</param>
    /// <param name="bigEndian">The descriptor byte order.</param>
    private static void WriteEntry(byte[] data, int header, string? name, uint type, uint offset, uint size,
        uint assetKey, uint nameKey, uint flags, bool bigEndian)
    {
        U32(data, header, type, bigEndian);
        U32(data, header + 4, offset, bigEndian);
        U32(data, header + 8, size, bigEndian);
        U32(data, header + 12, assetKey, bigEndian);
        U32(data, header + 16, nameKey, bigEndian);
        U32(data, header + 20, nameKey, bigEndian);
        U32(data, header + 28, flags, bigEndian);
        if (name is not null)
        {
            var bytes = Encoding.ASCII.GetBytes(name);
            if (bytes.Length is 0 or >= 160)
            {
                throw new ArgumentOutOfRangeException(nameof(name));
            }
            bytes.CopyTo(data, header + 32);
        }
    }

    /// <summary>Writes one independent descriptor word in its source byte order.</summary>
    /// <param name="data">The owned synthetic carrier.</param>
    /// <param name="position">The word's absolute position.</param>
    /// <param name="value">The unmodified native field.</param>
    /// <param name="bigEndian">Whether to encode most-significant byte first.</param>
    private static void U32(byte[] data, int position, uint value, bool bigEndian)
    {
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(position, 4), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(position, 4), value);
        }
    }

    /// <summary>Creates a complete headerless Deflate wrapper with the framework's independent compressor.</summary>
    /// <param name="raw">The exact decoded PAK or PAB coordinate space.</param>
    /// <returns>The original encoded wrapper bytes.</returns>
    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw);
        }
        return output.ToArray();
    }

    /// <summary>Creates an all-literal Okumura stream independently of the production LZSS decoder.</summary>
    /// <param name="raw">The exact decoded PAK or PAB coordinate space.</param>
    /// <returns>The original encoded wrapper with one literal flag byte per group of eight bytes.</returns>
    private static byte[] LzssLiterals(byte[] raw)
    {
        using var output = new MemoryStream();
        for (var index = 0; index < raw.Length; index += 8)
        {
            output.WriteByte(255);
            output.Write(raw, index, Math.Min(8, raw.Length - index));
        }
        return output.ToArray();
    }
}
