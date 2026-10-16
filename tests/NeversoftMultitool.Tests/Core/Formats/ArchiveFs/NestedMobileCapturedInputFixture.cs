// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Authors small native mobile containers independently of production parsers and writers.</summary>
internal static class NestedMobileCapturedInputFixture
{
    /// <summary>Creates reproducible poorly compressible bytes larger than the capture window.</summary>
    /// <returns>The decoded first member, whose DTRZ encoding also requires multiple capture reads.</returns>
    internal static byte[] Payload()
    {
        var bytes = new byte[80 * 1024 + 19];
        new Random(0x5eed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Creates an original directory-qualified descriptor without resolving its name.</summary>
    /// <param name="type">The established mobile grammar.</param>
    /// <param name="size">The actual complete input extent.</param>
    /// <returns>The original parent occurrence.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The type is outside this fixture cohort.</exception>
    internal static ArchiveEntry Entry(ArchiveAssetType type, long size) => new()
    {
        Name = type switch
        {
            ArchiveAssetType.J2meResource => "res2.raw",
            ArchiveAssetType.Zodiac => "THSL.dat",
            ArchiveAssetType.Dtrz => "game_data.dz",
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        },
        Directory = "packages",
        Size = size
    };

    /// <summary>Encodes two members using the selected independently authored grammar.</summary>
    /// <param name="type">The established mobile grammar.</param>
    /// <param name="first">The first decoded body.</param>
    /// <param name="second">The second decoded body.</param>
    /// <param name="declaredDelta">For DTRZ only, changes the first decoded-size declaration without changing its body.</param>
    /// <returns>The complete original encoded container.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The type is outside this fixture cohort.</exception>
    internal static byte[] Package(ArchiveAssetType type, byte[] first, byte[] second, int declaredDelta = 0)
        => type switch
        {
            ArchiveAssetType.J2meResource => Resource(first, second),
            ArchiveAssetType.Zodiac => Zodiac(first, second),
            ArchiveAssetType.Dtrz => Dtrz(first, second, declaredDelta),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

    /// <summary>Writes a big-endian resource extent and two contiguous resource descriptors.</summary>
    /// <param name="first">The first raw body.</param>
    /// <param name="second">The second raw body.</param>
    /// <returns>The complete resource bytes, including the native size prefix.</returns>
    private static byte[] Resource(byte[] first, byte[] second)
    {
        var bytes = new byte[25 + first.Length + second.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, checked((uint)bytes.Length - 4));
        bytes[4] = 2;
        bytes[5] = 17;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(11), checked((uint)first.Length));
        bytes[15] = 66;
        bytes[16] = 3;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(17), checked((uint)first.Length));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(21), checked((uint)second.Length));
        first.CopyTo(bytes, 25);
        second.CopyTo(bytes, 25 + first.Length);
        return bytes;
    }

    /// <summary>Writes native padded Zodiac paths and explicit contiguous source ranges.</summary>
    /// <param name="first">The first raw body.</param>
    /// <param name="second">The second raw body.</param>
    /// <returns>The complete Zodiac container.</returns>
    private static byte[] Zodiac(byte[] first, byte[] second)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(2u);
        var offset = 156;
        (string Name, byte[] Bytes)[] members = [("assets/one.bin", first), ("assets/two.bin", second)];
        foreach (var member in members)
        {
            var name = Encoding.ASCII.GetBytes(@"\PALM\PROGRAMS\TonyHawk-THSL\" + member.Name.Replace('/', '\\'));
            writer.Write(name);
            writer.Write(new byte[64 - name.Length]);
            writer.Write(0x12345678u);
            writer.Write(checked((uint)offset));
            writer.Write(checked((uint)member.Bytes.Length));
            offset += member.Bytes.Length;
        }
        writer.Write(first);
        writer.Write(second);
        return output.ToArray();
    }

    /// <summary>Writes two trailerless gzip-prefixed DEFLATE members and the native DTRZ directory.</summary>
    /// <param name="first">The first decoded body.</param>
    /// <param name="second">The second decoded body.</param>
    /// <param name="declaredDelta">Changes only the first decoded-size declaration.</param>
    /// <returns>The complete directory and encoded member bodies.</returns>
    private static byte[] Dtrz(byte[] first, byte[] second, int declaredDelta)
    {
        byte[][] payloads = [first, second];
        var encoded = new byte[payloads.Length][];
        for (var i = 0; i < payloads.Length; i++)
        {
            using var member = new MemoryStream();
            member.Write([0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0x0b]);
            using (var encoder = new DeflateStream(member, CompressionLevel.Optimal, leaveOpen: true))
            {
                encoder.Write(payloads[i]);
            }
            encoded[i] = member.ToArray();
        }
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("DTRZ"u8);
        writer.Write((ushort)2);
        writer.Write((ushort)2);
        writer.Write((byte)0);
        writer.Write("one.bin\0two.bin\0assets\0"u8);
        for (var i = 0; i < payloads.Length; i++)
        {
            writer.Write((ushort)1);
            writer.Write(checked((ushort)i));
            writer.Write(ushort.MaxValue);
        }
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        var offset = output.Position + payloads.Length * 16L;
        for (var i = 0; i < payloads.Length; i++)
        {
            var declared = checked((uint)(payloads[i].Length + (i == 0 ? declaredDelta : 0)));
            writer.Write(checked((uint)offset));
            writer.Write(declared);
            writer.Write(declared);
            writer.Write(8u);
            offset += encoded[i].Length;
        }
        foreach (var member in encoded)
        {
            writer.Write(member);
        }
        return output.ToArray();
    }
}
