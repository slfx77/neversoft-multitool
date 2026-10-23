// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class BonHeaderBoundsTests
{
    /// <summary>Rejects unsigned or oversized counts at the header before a large list can be allocated.</summary>
    [Theory]
    [InlineData(1u, uint.MaxValue)]
    [InlineData(4u, uint.MaxValue)]
    [InlineData(1u, 2147483647u)]
    [InlineData(4u, 2147483647u)]
    [InlineData(3u, 65535u)]
    public void ImpossibleCountFailsAtHeaderWithoutClosingBorrowedSource(uint version, uint count)
    {
        using var source = Header(version, count);
        var headerEnd = source.Length;

        var error = Assert.Throws<InvalidDataException>(() => BonArchive.GetFileList(source));

        Assert.Contains("material count", error.Message, StringComparison.Ordinal);
        Assert.Equal(headerEnd, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>Keeps the shortest valid material records and leaves trailing bytes unconsumed.</summary>
    [Theory]
    [InlineData(1u, 31)]
    [InlineData(3u, 15)]
    [InlineData(4u, 15)]
    public void MinimumUntexturedRecordsFitExactlyAndPreserveTrailingBytes(uint version, int materialBytes)
    {
        using var source = Header(version, 3);
        source.Position = source.Length;
        source.Write(new byte[materialBytes * 3]);
        source.WriteByte(0xA5);
        source.Position = 0;

        Assert.Empty(BonArchive.GetFileList(source));

        Assert.Equal(source.Length - 1, source.Position);
        Assert.Equal(0xA5, source.ReadByte());
        Assert.True(source.CanRead);
    }

    /// <summary>Rejects impossible material extents before entering the variable-length material reader.</summary>
    [Theory]
    [InlineData(1u, 30)]
    [InlineData(3u, 14)]
    [InlineData(4u, 14)]
    public void OneByteShortOfMinimumMaterialIsRejectedBeforeMaterialReads(uint version, int remainingBytes)
    {
        using var source = Header(version, 1);
        var headerEnd = source.Length;
        source.Position = headerEnd;
        source.Write(new byte[remainingBytes]);
        source.Position = 0;

        Assert.Throws<InvalidDataException>(() => BonArchive.GetFileList(source));

        Assert.Equal(headerEnd, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>Preserves borrowed-source ownership and prevents output or callbacks on header failure.</summary>
    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void ImpossibleCountCannotPublishOutputOrProgress(uint version)
    {
        using var source = Header(version, version == 3 ? ushort.MaxValue : uint.MaxValue);
        var output = Path.Combine("TestOutput", nameof(BonHeaderBoundsTests), Guid.NewGuid().ToString("N"));
        var callbacks = 0;

        Assert.Throws<InvalidDataException>(() => BonArchive.ExtractFiles(source, "broken.bon", output,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.True(source.CanRead);
    }

    /// <summary>Retains valid header-only archives across every supported BON version.</summary>
    [Theory]
    [InlineData(1u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void EmptyArchiveStillAcceptsHeaderOnly(uint version)
    {
        using var source = Header(version, 0);

        Assert.Empty(BonArchive.GetFileList(source));

        Assert.Equal(source.Length, source.Position);
        Assert.True(source.CanRead);
    }

    /// <summary>Authors only the literal version-specific header without using a production writer.</summary>
    private static MemoryStream Header(uint version, uint count)
    {
        var source = new MemoryStream();
        using var writer = new BinaryWriter(source, Encoding.ASCII, leaveOpen: true);
        writer.Write("Bon\0"u8);
        writer.Write(version);
        if (version == 3)
        {
            writer.Write(checked((ushort)count));
        }
        else
        {
            writer.Write(count);
        }
        source.Position = 0;
        return source;
    }
}
