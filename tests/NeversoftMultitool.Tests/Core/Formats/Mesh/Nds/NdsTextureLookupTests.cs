using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsTextureLookupTests
{
    private const uint RioSet = 0x1FE16A93;
    private const uint RioFirstPiece = 0x75F3581D;
    private const uint RioSecondPiece = 0x7614B27F;
    private const uint Direct16 = (uint)NdsTextureFormat.Direct16 << 26;
    private const int TexelBytes = 8 * 8 * 2;

    [Fact]
    public void NamedLevelReadsItsBankOnceWithoutScanningTheContainer()
    {
        using var container = new CountingArchive();
        var first = container.Add(NdsModelSet.GeometryName(RioSet, RioFirstPiece), []);
        var second = container.Add(NdsModelSet.GeometryName(RioSet, RioSecondPiece), []);
        var bank = container.Add(NdsModelSet.TextureBankName(RioSet), MakeBank(1));
        var texels = AddTexels(container, 1);
        container.Add(@".\unrelated.bin", [1, 2, 3]);
        var lookup = NdsTextureLookup.ForLevel(container, TestContext.Current.CancellationToken);
        var groups = TexturedGroups(0);

        Assert.Empty(container.Reads);
        var texture = lookup.For(first, groups);
        Assert.NotNull(texture);
        Assert.Equal(1u, Assert.Single(texture.Bank).PixelId);
        Assert.Equal(1u, Assert.Single(lookup.For(second, groups)!.Bank).PixelId);
        Assert.Same(bank, Assert.Single(container.Reads));

        Assert.Equal(TexelBytes, texture.ReadTexels(1)?.Length);
        Assert.Same(texels, container.Reads[^1]);
    }

    [Fact]
    public void NamedLevelValidatesOnlyTheSlotsItUsesWhenTheBankIsIncomplete()
    {
        using var container = new CountingArchive();
        var geometry = container.Add(NdsModelSet.GeometryName(RioSet, RioFirstPiece), []);
        var bank = container.Add(NdsModelSet.TextureBankName(RioSet), MakeBank(1, 2));
        AddTexels(container, 2);
        var lookup = NdsTextureLookup.ForLevel(container, TestContext.Current.CancellationToken);

        Assert.Equal(2u, lookup.For(geometry, TexturedGroups(1))!.Bank[1].PixelId);
        Assert.Null(lookup.For(geometry, TexturedGroups(0)));
        Assert.Same(bank, Assert.Single(container.Reads));
    }

    [Fact]
    public void DuplicateNamedBanksUseTheLastValidOccurrence()
    {
        using var container = new CountingArchive();
        var geometry = container.Add(NdsModelSet.GeometryName(RioSet, RioFirstPiece), []);
        var bankName = NdsModelSet.TextureBankName(RioSet);
        container.Add(bankName, MakeBank(1));
        container.Add(bankName, MakeBank(2));
        container.Add(bankName, MakeBank(3));
        AddTexels(container, 1);
        AddTexels(container, 2);
        var lookup = NdsTextureLookup.ForLevel(container, TestContext.Current.CancellationToken);

        Assert.Equal(2u, Assert.Single(lookup.For(geometry, TexturedGroups(0))!.Bank).PixelId);
        Assert.Equal(container.Entries, container.Reads);
    }

    [Fact]
    public void FailedNamedBankReadCanBeRetried()
    {
        using var container = new CountingArchive();
        var geometry = container.Add(NdsModelSet.GeometryName(RioSet, RioFirstPiece), []);
        var bank = container.Add(NdsModelSet.TextureBankName(RioSet), MakeBank(1, 2));
        AddTexels(container, 2);
        var lookup = NdsTextureLookup.Build(container, TestContext.Current.CancellationToken);
        container.FailNextRead = bank;

        Assert.Null(lookup.For(geometry, TexturedGroups(1)));
        var texture = lookup.For(geometry, TexturedGroups(1));
        Assert.NotNull(texture);
        Assert.Equal(2u, texture.Bank[1].PixelId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnnamedModelOnlyUsesAUniqueCompatibleBank(bool ambiguous)
    {
        using var container = new CountingArchive();
        var geometry = container.Add(@".\unknown.bin", []);
        container.Add(@".\first.bin", MakeBank(1));
        AddTexels(container, 1);
        if (ambiguous)
        {
            container.Add(@".\second.bin", MakeBank(2));
            AddTexels(container, 2);
        }

        var lookup = NdsTextureLookup.ForLevel(container, TestContext.Current.CancellationToken);
        Assert.Null(lookup.For(geometry, []));
        Assert.Empty(container.Reads);

        var texture = lookup.For(geometry, TexturedGroups(0));
        if (ambiguous)
        {
            Assert.Null(texture);
        }
        else
        {
            Assert.NotNull(texture);
            Assert.Equal(1u, Assert.Single(texture.Bank).PixelId);
        }

        Assert.Equal(container.Entries, container.Reads);
    }

    private static NdsGeometryGroup[] TexturedGroups(int index)
    {
        return
        [
            new NdsGeometryGroup
            {
                Material = new NdsMaterialKey(Direct16, 0, 0, index),
                Indices = { 0, 1, 2 }
            }
        ];
    }

    private static ArchiveEntry AddTexels(CountingArchive container, uint id)
    {
        return container.Add($@".\{id:x8}.texture.bin", new byte[TexelBytes]);
    }

    private static byte[] MakeBank(params uint[] pixels)
    {
        var data = new byte[8 + 28 * pixels.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)pixels.Length);
        for (var i = 0; i < pixels.Length; i++)
        {
            var record = data.AsSpan(8 + i * 28, 28);
            BinaryPrimitives.WriteUInt32LittleEndian(record, pixels[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], TexelBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], Direct16);
        }

        return data;
    }

    private sealed class CountingArchive : IArchiveFileSystem
    {
        private readonly List<ArchiveEntry> _entries = [];
        private readonly Dictionary<ArchiveEntry, byte[]> _data = [];

        public string DisplayPath => "memory::nds-texture-lookup";
        public string ContainerPath => "memory";
        public ArchiveAssetType Type => ArchiveAssetType.Gob;
        public int NestingDepth => 0;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries => _entries;
        public List<ArchiveEntry> Reads { get; } = [];
        public ArchiveEntry? FailNextRead { get; set; }

        public ArchiveEntry Add(string path, byte[] data)
        {
            var entry = new ArchiveEntry { Name = path[2..], Size = data.Length, Crc = GobNames.Hash(path) };
            _entries.Add(entry);
            _data.Add(entry, data);
            return entry;
        }

        public byte[] ReadEntry(ArchiveEntry entry)
        {
            Reads.Add(entry);
            if (ReferenceEquals(entry, FailNextRead))
            {
                FailNextRead = null;
                throw new EndOfStreamException();
            }

            return _data[entry];
        }

        public ArchiveEntry? FindByPath(string relativePath) => throw new NotSupportedException();
        public ArchiveEntry? FindByName(string basename) => throw new NotSupportedException();
        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => throw new NotSupportedException();
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
