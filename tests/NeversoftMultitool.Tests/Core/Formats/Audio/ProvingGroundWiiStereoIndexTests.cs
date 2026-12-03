// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class ProvingGroundWiiStereoIndexTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)";
    private const long FixtureWadLength = 896;

    [Fact]
    public void UsesTheSlaveAtTheSameHdsIndexInsteadOfSortingTheSecondColumn()
    {
        Assert.True(ProvingGroundWiiStereoIndex.TryRead(FixtureHdp(), Words(1, 4, 7, 5), FixtureWadLength,
            out var index));

        Assert.Equal(2, index.Count);
        Assert.Equal<uint>([1, 4], index.EnumeratePairs().Select(pair => pair.Master.Checksum));
        Assert.True(index.TryGetPair(1, out var first));
        Assert.Equal(new ProvingGroundWiiStereoPair(new(1, 0, 112), new(7, 784, 112)), first);
        Assert.True(index.TryGetPair(4, out var second));
        Assert.Equal(new ProvingGroundWiiStereoPair(new(4, 128, 96), new(5, 256, 96)), second);
        Assert.False(index.TryGetPair(7, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UsesTheFlagsAtTheOriginalMidpointWhenAKeyAlsoNamesAMonoEntry(bool stereoAtMidpoint)
    {
        var master = Words(0, 0x01000070, 1);
        var mono = Words(128, 0x70, 1);
        var slave = Words(256, 0x03000070, 7);
        var hdp = stereoAtMidpoint
            ? Join(Words(3, 16, 0, 0), mono, master, slave)
            : Join(Words(3, 16, 0, 0), master, mono, slave);

        Assert.True(ProvingGroundWiiStereoIndex.TryRead(hdp, Words(1, 7), 368, out var index));
        Assert.Equal(stereoAtMidpoint, index.TryGetPair(1, out var pair));
        Assert.Equal(stereoAtMidpoint ? 1 : 0, index.Count);
        if (stereoAtMidpoint)
        {
            Assert.Equal(new ProvingGroundWiiStereoChannel(1, 0, 112), pair.Master);
        }
    }

    [Theory]
    [InlineData(true, 0, uint.MaxValue)]   // Declared count exceeds the available records.
    [InlineData(true, 4, 4u)]             // The table overlaps its own header.
    [InlineData(true, 4, 15u)]            // The record table is not word aligned.
    [InlineData(true, 16, uint.MaxValue)] // The master escapes the WAD.
    [InlineData(true, 20, 0x02000070u)]   // There is no flag-2 stream in the retail index.
    [InlineData(true, 20, 0x01000000u)]   // An empty channel range cannot be replayed.
    [InlineData(true, 24, 8u)]            // A descending key breaks runtime lookup.
    [InlineData(true, 40, 223u)]          // These two linked channels overlap.
    [InlineData(true, 44, 0x00000060u)]   // The linked slave has mono flags.
    [InlineData(false, 4, 1u)]           // Duplicate HDS master.
    [InlineData(false, 8, 4u)]           // A master cannot be its peer's slave.
    [InlineData(false, 12, 7u)]          // Both rows claim the same slave.
    [InlineData(false, 12, 99u)]         // The slave is missing from the HDP.
    public void RejectsBrokenIndexes(bool mutateHdp, int offset, uint value)
    {
        var hdp = FixtureHdp();
        var hds = Words(1, 4, 7, 5);
        BinaryPrimitives.WriteUInt32LittleEndian((mutateHdp ? hdp : hds).AsSpan(offset), value);

        Assert.False(ProvingGroundWiiStereoIndex.TryRead(hdp, hds, FixtureWadLength, out var index));
        Assert.Null(index);
    }

    [Fact]
    public void RejectsPartialTablesAndARangePastTheEndOfTheWad()
    {
        var hdp = FixtureHdp();
        var hds = Words(1, 4, 7, 5);

        Assert.False(ProvingGroundWiiStereoIndex.TryRead(hdp.AsSpan(0, hdp.Length - 1), hds,
            FixtureWadLength, out _));
        Assert.False(ProvingGroundWiiStereoIndex.TryRead(hdp, hds.AsSpan(0, hds.Length - 1),
            FixtureWadLength, out _));
        Assert.False(ProvingGroundWiiStereoIndex.TryRead(hdp, hds, FixtureWadLength - 1, out _));
    }

    [Theory]
    [InlineData("e", 26, true)]
    [InlineData("f", 26, false)]
    [InlineData("g", 26, false)]
    [InlineData("i", 26, true)]
    [InlineData("s", 27, false)]
    public void RetailLanguageIndexesBindTheWorldBedsAndUseTheirOwnDuplicateLookupOrder(
        string language, int activePairs, bool duplicateCueIsStereo)
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Sample builds unavailable.");
        var streams = Path.Combine(builds!, paths.ResolveBuildName(Build), "streams");
        Assert.SkipWhen(!Directory.Exists(streams), "Proving Ground Wii stream directory unavailable.");
        var hdp = Path.Combine(streams, $"streamsn{language}f.hdp");
        var hds = Path.Combine(streams, $"streamsn{language}f.hds");
        var wad = Path.Combine(streams, "streamsn.wad");

        Assert.True(ProvingGroundWiiStereoIndex.TryRead(File.ReadAllBytes(hdp), File.ReadAllBytes(hds),
            new FileInfo(wad).Length, out var index));
        Assert.Equal(activePairs, index.Count);
        Assert.True(index.TryGetPair(0x94AA_ED5A, out var baltimore));
        Assert.Equal(new ProvingGroundWiiStereoPair(
            new(0x94AA_ED5A, 1_413_120, 1_179_744), new(0x3521_0217, 2_594_816, 1_179_744)), baltimore);
        Assert.True(index.TryGetPair(0xDBD2_5C8A, out var moon));
        Assert.Equal(new ProvingGroundWiiStereoPair(
            new(0xDBD2_5C8A, 10_735_616, 1_130_592), new(0xB3BD_A872, 11_868_160, 1_130_592)), moon);
        Assert.False(index.TryGetPair(0xEAE2_6890, out _)); // Pigeons is a mono cue.
        Assert.Equal(duplicateCueIsStereo, index.TryGetPair(0x4FE8_2E4C, out var duplicate));
        if (duplicateCueIsStereo)
        {
            Assert.Equal(new ProvingGroundWiiStereoChannel(0x4FE8_2E4C, 32_458_752, 6_112), duplicate.Master);
        }
    }

    private static byte[] FixtureHdp() => Words(4, 16, 0, 0,
        0, 0x01000070, 1,
        128, 0x01000060, 4,
        256, 0x03000060, 5,
        784, 0x03000070, 7);

    private static byte[] Words(params uint[] words)
    {
        var bytes = new byte[words.Length * sizeof(uint)];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * sizeof(uint)), words[i]);
        }

        return bytes;
    }

    private static byte[] Join(params byte[][] chunks) => chunks.SelectMany(static chunk => chunk).ToArray();
}
