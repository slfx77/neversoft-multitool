// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using static NeversoftMultitool.Tests.Core.Formats.Saves.SaveBuilder;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>The container of the PlayStation 2 games' saves: its header, its checksums and its shortened names.</summary>
public sealed class NeversoftSaveFileTests
{
    private const byte Integer = 1;
    private const byte Name8 = 0x80;
    private const byte Name16 = 0x40;

    /// <summary>Both structs decode, with one-byte and two-byte name indexes and a name stored in full.</summary>
    [Fact]
    public void BothStructsDecodeWithEveryKindOfName()
    {
        var file = Save(7, Struct([Integer | Name8, 1, .. Word(5)]),
            Struct([Integer | Name16, 1, 0, .. Word(6)], Field(Integer, "epsilon", Word(8))));

        var save = NeversoftSaveFile.Read(file, Names);

        Assert.Equal(7, save.Header.Version);
        Assert.Equal((Key("beta"), 5), Pair(Assert.Single(save.Summary)));
        Assert.Equal([(Key("delta"), 6), (Key("epsilon"), 8)], save.Data.Select(Pair));
    }

    /// <summary>One changed byte anywhere in the header or the data is noticed; the padding after it is not looked at.</summary>
    [Fact]
    public void AChangedByteIsRefusedAndPaddingIsIgnored()
    {
        var file = Save(1, Struct(Field(Integer, "a", Word(1))), Struct(Field(Integer, "b", Word(2))));
        var data = NeversoftSaveHeader.TryRead(file)!.Value.DataBytes;

        for (var at = 0; at < data; at++)
        {
            var changed = (byte[])file.Clone();
            changed[at] ^= 1;
            Assert.Null(NeversoftSaveHeader.TryRead(changed));
        }

        file[data] ^= 1;
        Assert.NotNull(NeversoftSaveHeader.TryRead(file));
        Assert.Null(NeversoftSaveHeader.TryRead(file.AsSpan(0, data - 1)));
        Assert.Null(NeversoftSaveHeader.TryRead([]));
    }

    /// <summary>A name index past the end of the table, or with both index marks, means the tables are another game's.</summary>
    [Theory]
    [InlineData(new byte[] { Integer | Name8, 2, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { Integer | Name16, 2, 0, 0, 0, 0, 0, 0 })]
    [InlineData(new byte[] { Integer | Name8 | Name16, 0, 0, 0, 0, 0, 0, 0 })]
    public void NamesOutsideTheTablesAreRefused(byte[] data)
    {
        Assert.Throws<InvalidDataException>(() => QbStructBuffer.Parse(data, Names));
    }

    /// <summary>The one set of tables that decodes is used; none or two are an error.</summary>
    [Fact]
    public void OnlyASingleFittingSetOfTablesIsUsed()
    {
        var small = new NeversoftSaveScripts("small", new QbStructNameTables([1], []));
        var large = new NeversoftSaveScripts("large", new QbStructNameTables([1, 2], []));
        byte[] data = [Integer | Name8, 1, 0, 0, 0, 0, 0];

        var (scripts, fields) = NeversoftSaveScripts.Fit([small, large], names => QbStructBuffer.Parse(data, names));

        Assert.Equal("large", scripts.NamesPath);
        Assert.Equal(2u, Assert.Single(fields).NameChecksum);
        Assert.Throws<InvalidDataException>(() => NeversoftSaveScripts.Fit([small], names => QbStructBuffer.Parse(data, names)));
        Assert.Throws<InvalidDataException>(() => NeversoftSaveScripts.Fit([large, large], names => QbStructBuffer.Parse(data, names)));
    }

    private static (uint, int) Pair(QbStructBuffer.Component field) => (field.NameChecksum, (int)field.Value!);
}
