using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NameHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class PsxSkaterSelectPoseTests(TestPaths paths)
{
    [Theory]
    [InlineData(@"CD\HAWK.PSX", "hawk_fe.psx", "hawk_head")]
    [InlineData("players/ROWLEY_F.PSX", "rowley_f.psx", "rowley_head")]
    [InlineData("steamr.psx", "steamr_f.psx", "steamer_head")]
    [InlineData("skater_f.psx", "skater_f.psx", "soldier_head")]
    [InlineData("items.psx", null, null)]
    [InlineData("hawk.ska", null, null)]
    public void SelectsOnlyTheExactRosterBank(string entry, string? bank, string? head)
    {
        Assert.Equal(bank, PsxSkaterSelectPose.GetBankFileName(entry));
        Assert.Equal(head, PsxSkaterSelectPose.GetHeadPartName(entry));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetailDiscSelectsOneOriginalGameplayAndMenuPairPerActor(bool extractedCopies)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "CD.wad");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7]);
        File.WriteAllBytes(Path.ChangeExtension(path, ".hed"), WadRetainedArchiveFixture.Ps1Index(
            ("HAWK_FE.PSX", 0, 1), ("hawk.psx", 1, 1), ("rowley_f.psx", 2, 1), ("items.psx", 3, 1),
            ("muska.psx", 4, 1), ("MUSKA.PSX", 5, 1), ("muska_fe.psx", 6, 1)));
        var archive = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var selected = new Dictionary<string, AssetSource>(StringComparer.OrdinalIgnoreCase);
        var hawk = Path.Combine(directory.Path, "CD", "hawk.psx");
        if (extractedCopies)
        {
            var flat = Path.Combine(directory.Path, "hawk.psx");
            selected.Add(flat, new FileSystemAssetSource(flat));
            selected.Add(hawk, new FileSystemAssetSource(hawk));
        }

        PsxSkaterSelectPose.SelectDiscSources(archive, selected, TestContext.Current.CancellationToken);

        Assert.Equal(2, selected.Count);
        var game = Assert.IsType<ArchiveAssetSource>(selected[hawk]);
        Assert.Equal("hawk.psx", game.EntryName);
        Assert.Equal(new byte[] { 2 }, game.ReadBytes());
        Assert.Equal(new byte[] { 1 }, game.TryReadRelativeCompanion("hawk_fe.psx"));
        Assert.Equal("rowley_f.psx", selected[Path.Combine(directory.Path, "CD", "rowley.psx")].EntryName);
    }

    [Fact]
    public void ParsedGameplayModelReadsOnlyItsMenuSiblingAndKeepsItsOriginalSamples()
    {
        var game = Bank(false);
        var menu = Bank(true);
        var source = new RosterSource("HAWK.PSX", game, menu);
        var model = PsxMeshFile.ParseHeaderOnly(game);
        Assert.NotNull(model);
        var animation = PsxSkaterSelectPose.TryRead(source, model, TestContext.Current.CancellationToken);
        Assert.NotNull(animation);
        Assert.Equal(19, animation.BoneCount);
        Assert.Equal(29, animation.FrameCount);
        Assert.Equal(321, animation.Channels[0, 0, PsxSkaterSelectPose.SampleTick]);
        Assert.Equal(0, source.PrimaryReads);
        Assert.Equal(["hawk_fe.psx"], source.SiblingReads);

        var selectedMenu = new RosterSource("hawk_fe.psx", menu);
        var direct = PsxSkaterSelectPose.TryRead(selectedMenu, TestContext.Current.CancellationToken);
        Assert.NotNull(direct);
        Assert.Equal(animation.Channels.Cast<short>(), direct.Channels.Cast<short>());
        Assert.Equal(1, selectedMenu.PrimaryReads);
        Assert.Empty(selectedMenu.SiblingReads);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("renamed-skater")]
    [InlineData("joint-order")]
    [InlineData("parent-order")]
    [InlineData("cycle")]
    [InlineData("multiple-slots")]
    [InlineData("truncated-stream")]
    public void MissingOrIncompatibleBankDeclinesWithoutGuessing(string defect)
    {
        var game = Bank(false);
        var source = new RosterSource("hawk.psx", game, defect == "missing" ? null : Bank(true, defect));
        Assert.Null(PsxSkaterSelectPose.TryRead(source, TestContext.Current.CancellationToken));
        Assert.Equal(["hawk_fe.psx"], source.SiblingReads);
    }

    [CorpusFact]
    public void RetailRosterPairsSampleTheSameClipAsTheirOwnSelectBank()
    {
        var anchor = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "hawk.psx");
        Assert.SkipWhen(anchor == null, "The retail THPS1 PlayStation disc is unavailable.");
        var directory = Path.GetDirectoryName(anchor)!;
        var token = TestContext.Current.CancellationToken;
        foreach (var stem in new[] { "hawk", "burnq", "campb", "glif", "lasek", "muska", "rowley", "rynld", "steamr", "thomas", "fatcop", "skater" })
        {
            var gameplay = new FileSystemAssetSource(Path.Combine(directory, stem + ".psx"));
            var bankName = PsxSkaterSelectPose.GetBankFileName(gameplay.EntryName);
            Assert.NotNull(bankName);
            var menu = new FileSystemAssetSource(Path.Combine(directory, bankName));
            var model = PsxMeshFile.Parse(gameplay.ReadBytes(), bakeColourPulses: false);
            Assert.NotNull(model);
            var result = PsxSkaterSelectPose.TryRead(gameplay, model, token);
            Assert.NotNull(result);
            var expected = PsxAnimationBank.DecodeSlot(menu, 19, 0);
            Assert.Equal(29, result.FrameCount);
            Assert.Equal(expected.Channels.Cast<short>(), result.Channels.Cast<short>());
            Assert.True(result.Channels.Cast<short>().Any(value => value != 0));
        }
    }

    private static byte[] Bank(bool menu, string defect = "")
    {
        const int parts = 19;
        const int meshCountOffset = 12 + 36 * parts;
        const int metadata = meshCountOffset + 4 + parts * 4;
        const int sampleLength = parts * 6 + 2;
        const int payloadLength = 12 + sampleLength;
        const int hier = metadata + 8 + payloadLength;
        const int stop = hier + 8 + 40;
        var data = new byte[stop + 8 + parts * 4];
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
        U32(0, 0x00020004);
        U32(4, metadata);
        U32(8, parts);
        U32(meshCountOffset, parts);
        U32(metadata, PsxMeshFile.HierChunkV2Tag);
        U32(metadata + 4, payloadLength);
        U32(metadata + 8, !menu || defect == "multiple-slots" ? 2u : 1u);
        U32(metadata + 12, defect == "truncated-stream" ? payloadLength - 1u : 12u);
        U16(metadata + 16, 29);
        // Mode 14 repeats one signed word; the other 113 mode-15 channels contain zeros.
        data.AsSpan(metadata + 20, sampleLength).Fill(15);
        data[metadata + 20] = 14;
        U16(metadata + 21, 321);
        U32(hier, 0x52454948);
        U32(hier + 4, 40);
        if (defect == "parent-order")
            U16(hier + 12, 1);
        if (defect == "cycle")
        {
            U16(hier + 10, 2);
            U16(hier + 12, 1);
        }
        U32(stop, uint.MaxValue);
        for (var i = 0; i < parts; i++)
            U32(stop + 4 + i * 4, (uint)(i + 1));
        U32(stop + 4, NameHash.Hash("hawk_pelvis"));
        U32(stop + 8, NameHash.Hash(defect == "renamed-skater" ? "rowley_head" : "hawk_head"));
        if (defect == "joint-order")
        {
            U32(stop + 12, 4);
            U32(stop + 16, 3);
        }
        return data;
    }

    private sealed class RosterSource(string name, byte[] primary, byte[]? sibling = null) : AssetSource
    {
        public override string DisplayName => name;
        public override string EntryName => name;
        internal int PrimaryReads { get; private set; }
        internal List<string> SiblingReads { get; } = [];
        public override byte[] ReadBytes()
        {
            PrimaryReads++;
            return primary;
        }
        public override byte[]? TryReadRelativeCompanion(string relativePath)
        {
            SiblingReads.Add(relativePath);
            return sibling;
        }
        public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();
        public override byte[]? TryReadCompanion(string nameWithExtension) => throw new NotSupportedException();
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null) =>
            throw new NotSupportedException();
    }
}
