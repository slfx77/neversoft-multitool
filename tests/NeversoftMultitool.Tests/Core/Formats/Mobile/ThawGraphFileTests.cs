using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawGraphFileTests
{
    [Fact]
    public void IndexedImages_KeepOriginalPaletteSnapshotsAndExactLocalReferenceOrder()
    {
        var bytes = ThawGraphFixture.Images();
        var before = bytes.ToArray();
        var graph = ThawGraphFile.Parse(bytes);
        Assert.True(graph.Complete);
        Assert.Equal(bytes.Length, graph.ParsedEndOffset);
        Assert.Equal([0, 2], graph.Roots);
        Assert.Equal(new short[] { 2, 3, 7, 3 }, graph.Nodes.Select(node => node.Type));
        Assert.Equal([0, 1, 2, 0, 3], graph.References.Select(reference => reference.NodeIndex));
        Assert.Equal(["new", "new", "new", "local", "new"],
            graph.References.Select(reference => reference.Scope));
        Assert.Equal(1, graph.Nodes[0].PaletteNode);
        Assert.Equal(3, graph.Nodes[2].PaletteNode);
        Assert.Equal(0, graph.Nodes[2].TemplateNode);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 128 }, graph.Nodes[0].Pixels);
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 255, 0, 128 }, graph.Nodes[2].Pixels);
        Assert.NotEqual(graph.Nodes[0].PngSha256, graph.Nodes[2].PngSha256);
        Assert.Equal((2, 1), (graph.Nodes[0].Width, graph.Nodes[0].Height));
        Assert.Equal(before, bytes);
    }

    [Fact]
    public void PaletteVariantImages_AggregateBothPixelAndEncodedBudgets()
    {
        var bytes = ThawGraphFixture.Images();
        var graph = ThawGraphFile.Parse(bytes);
        var singlePngBytes = graph.Nodes[0].Png!.Length;
        Assert.Equal(singlePngBytes, graph.Nodes[2].Png!.Length);
        // Each image alone fits; only the second shared-template snapshot
        // exceeds these bounds. Four pixels and two tiny PNGs are sufficient.
        var pixelError = Assert.Throws<InvalidDataException>(() =>
            ThawGraphFile.Parse(bytes, 3, singlePngBytes * 2));
        Assert.Contains("pixel decode budget", pixelError.Message);
        var encodedError = Assert.Throws<InvalidDataException>(() =>
            ThawGraphFile.Parse(bytes, 4, singlePngBytes));
        Assert.Contains("encoded-byte budget", encodedError.Message);
        Assert.True(ThawGraphFile.Parse(bytes, 4, singlePngBytes * 2).Complete);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(16 * 1024 * 1024 + 1, 1)]
    [InlineData(1, 64 * 1024 * 1024 + 1)]
    public void InternalBudgetOverrides_CannotDisableOrRaiseProductionLimits(int pixels, int encoded)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThawGraphFile.Parse(ThawGraphFixture.Images(), pixels, encoded));
    }

    [Fact]
    public void PrimitiveRoots_NullRepeatedLocalReferencesAndSignedValuesRemainExplicit()
    {
        var bytes = ThawGraphFixture.Graph(5, 3, stream =>
        {
            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, -123456);
            ThawGraphFixture.Compact(stream, 2);
            ThawGraphFixture.Compact(stream, 1);
            ThawGraphFixture.Node(stream, -4);
            ThawGraphFixture.Compact(stream, -32768);
            ThawGraphFixture.Node(stream, 22);
            ThawGraphFixture.Compact(stream, 2);
            ThawGraphFixture.I32(stream, int.MinValue);
            ThawGraphFixture.I32(stream, int.MaxValue);
        });
        var graph = ThawGraphFile.Parse(bytes);
        Assert.True(graph.Complete);
        Assert.Equal([0, 0, null, 1, 2], graph.Roots);
        Assert.Equal(-123456, graph.Nodes[0].ScalarValue);
        Assert.Equal(-32768, graph.Nodes[1].ScalarValue);
        Assert.Equal(new[] { int.MinValue, int.MaxValue }, graph.Nodes[2].IntegerValues);
    }

    [Fact]
    public void UnknownObjectType_IsAnExplicitPartialGraphWithoutGuessedBytes()
    {
        var bytes = ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 23);
            stream.Write([99, 88, 77]);
        });
        var graph = ThawGraphFile.Parse(bytes);
        Assert.False(graph.Complete);
        Assert.Contains("type 23", graph.UnsupportedReason);
        Assert.Equal(15, graph.ParsedEndOffset);
        Assert.False(graph.Nodes[0].Parsed);
        Assert.Null(graph.Nodes[0].Bytes);
        Assert.Empty(graph.Roots);
    }

    [Fact]
    public void ExternalReference_IsRetainedAsUnresolvedAndNeverReboundToLocalIndex()
    {
        var bytes = ThawGraphFixture.Graph(2, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 13);
            ThawGraphFixture.I32(stream, 123);
            ThawGraphFixture.Compact(stream, 2);
        }, [17]);
        var graph = ThawGraphFile.Parse(bytes);
        Assert.False(graph.Complete);
        Assert.Contains("external object tables", graph.UnsupportedReason);
        Assert.Equal([17], graph.DependencyMetadata);
        Assert.Equal("unresolved external/local reference", graph.References[^1].Scope);
        Assert.Null(graph.References[^1].NodeIndex);
        Assert.Equal([0], graph.Roots);
    }

    [Fact]
    public void SerializedMidiAndByteStrings_PreserveExactPayloads()
    {
        var bytes = ThawGraphFixture.Graph(2, 2, stream =>
        {
            ThawGraphFixture.Node(stream, 12);
            ThawGraphFixture.I32(stream, ThawGraphFixture.Midi.Length);
            stream.Write(ThawGraphFixture.Midi);
            ThawGraphFixture.Node(stream, 17);
            ThawGraphFixture.Compact(stream, 4);
            stream.Write([65, 255, 0, 66]);
        });
        var graph = ThawGraphFile.Parse(bytes);
        Assert.True(graph.Complete);
        Assert.Equal("SMF MIDI", graph.Nodes[0].PayloadKind);
        Assert.Equal(ThawGraphFixture.Midi, graph.Nodes[0].Bytes);
        Assert.Equal(new byte[] { 65, 255, 0, 66 }, graph.Nodes[1].Bytes);
    }

    [Fact]
    public void EveryTruncatedFullySupportedImageGraph_IsRejected()
    {
        var data = ThawGraphFixture.Images();
        for (var length = 0; length < data.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => ThawGraphFile.Parse(data[..length]));
        }
    }

    [Theory]
    [InlineData("palette-crc")]
    [InlineData("retain")]
    [InlineData("reference")]
    [InlineData("trailing")]
    [InlineData("nodes")]
    [InlineData("roots")]
    [InlineData("negative-dependencies")]
    [InlineData("noncanonical")]
    public void MalformedSupportedGraph_CannotBecomeASuccessfulPartialExport(string kind)
    {
        var data = ThawGraphFixture.Images(kind != "retain");
        switch (kind)
        {
            case "palette-crc": data[^1] ^= 1; break;
            case "reference": data[13] = 126; break;
            case "trailing": data = [.. data, 0]; break;
            case "nodes": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(9), 3); break;
            case "roots": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(5), 1); break;
            case "negative-dependencies": BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(1), -1); break;
            case "noncanonical": data = [.. data[..13], 1, 0, .. data[14..]]; break;
        }

        Assert.Throws<InvalidDataException>(() => ThawGraphFile.Parse(data));
    }

    [Theory]
    [InlineData("payload-length")]
    [InlineData("track-length")]
    [InlineData("track-count")]
    [InlineData("trailing")]
    public void MediaContainerBounds_CannotCrossTheSerializedNode(string kind)
    {
        var midi = ThawGraphFixture.Midi.ToArray();
        if (kind == "track-length")
        {
            BinaryPrimitives.WriteInt32BigEndian(midi.AsSpan(18), 999);
        }

        if (kind == "track-count")
        {
            BinaryPrimitives.WriteInt16BigEndian(midi.AsSpan(10), 2);
        }

        if (kind == "trailing")
        {
            midi = [.. midi, 0];
        }

        var bytes = ThawGraphFixture.Graph(1, 1, stream =>
        {
            ThawGraphFixture.Node(stream, 12);
            ThawGraphFixture.I32(stream, kind == "payload-length" ? -1 : midi.Length);
            stream.Write(midi);
        });
        Assert.Throws<InvalidDataException>(() => ThawGraphFile.Parse(bytes));
    }
}

internal static class ThawGraphFixture
{
    internal static readonly byte[]
        Midi = Convert.FromHexString("4d546864000000060000000101e04d54726b0000000400ff2f00");

    internal static byte[] Images(bool retain = true)
    {
        return Graph(2, 4, stream =>
        {
            var ihdr = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(ihdr, 2);
            BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), 1);
            ihdr[8] = 8;
            ihdr[9] = 3;
            byte[] compressed;
            using (var buffer = new MemoryStream())
            {
                using (var zlib = new ZLibStream(buffer, CompressionLevel.SmallestSize, true))
                {
                    zlib.Write([0, 0, 1]);
                }

                compressed = buffer.ToArray();
            }

            var header = CrcPayload("IHDR", ihdr);
            var alpha = CrcPayload("tRNS", [255, 128]);
            var idat = CrcPayload("IDAT", compressed);
            Node(stream, 2);
            I32(stream, header.Length + alpha.Length + 4 + idat.Length + 2);
            Compact(stream, 2);
            Compact(stream, 2);
            stream.WriteByte(retain ? (byte)1 : (byte)0);
            stream.Write(header);
            stream.Write(alpha);
            I32(stream, compressed.Length);
            stream.Write(idat);
            stream.Write([0, 0]);
            Palette(stream, [255, 0, 0, 0, 255, 0]);
            Node(stream, 7);
            Compact(stream, 2);
            Palette(stream, [0, 0, 255, 255, 255, 0]);
        });
    }

    internal static byte[] Graph(int roots, int nodes, Action<MemoryStream> write, short[]? dependencies = null)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(0);
        I32(stream, dependencies?.Length ?? 0);
        foreach (var dependency in dependencies ?? [])
        {
            Compact(stream, dependency);
        }

        I32(stream, roots);
        I32(stream, nodes);
        write(stream);
        return stream.ToArray();
    }

    internal static void Node(Stream stream, short type)
    {
        Compact(stream, 0);
        Compact(stream, type);
    }

    internal static void I32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    internal static void Compact(Stream stream, short value)
    {
        var remaining = (int)value;
        while (true)
        {
            var part = remaining & 127;
            remaining >>= 7;
            var done = (remaining == 0 && (part & 64) == 0) || (remaining == -1 && (part & 64) != 0);
            stream.WriteByte((byte)((part << 1) | (done ? 0 : 1)));
            if (done)
            {
                return;
            }
        }
    }

    private static void Palette(Stream stream, byte[] colors)
    {
        Compact(stream, 0);
        Compact(stream, (short)(colors.Length / 3));
        stream.Write(CrcPayload("PLTE", colors));
    }

    private static byte[] CrcPayload(string kind, byte[] bytes)
    {
        var result = new byte[bytes.Length + 4];
        bytes.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(bytes.Length),
            Crc32.HashToUInt32([.. Encoding.ASCII.GetBytes(kind), .. bytes]));
        return result;
    }

    internal static byte[] Bundle(params byte[][] members)
    {
        using var count = new MemoryStream();
        Compact(count, (short)members.Length);
        var position = 8 + (int)count.Length + members.Length * 4;
        var total = position + members.Sum(member => member.Length);
        using var output = new MemoryStream();
        I32(output, 4096);
        I32(output, total);
        output.Write(count.ToArray());
        foreach (var member in members)
        {
            I32(output, position);
            position += member.Length;
        }

        foreach (var member in members)
        {
            output.Write(member);
        }

        return output.ToArray();
    }

    internal static void WriteBundle(string directory, params byte[][] members)
    {
        Directory.CreateDirectory(directory);
        var bytes = Bundle(members);
        for (var position = 0; position < bytes.Length; position += 4096)
        {
            File.WriteAllBytes(Path.Combine(directory, $"game.{position / 4096}"),
                bytes.AsSpan(position, Math.Min(4096, bytes.Length - position)).ToArray());
        }
    }
}