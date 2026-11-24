// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsLevelLightsTests(TestPaths paths)
{
    [CorpusFact]
    public void AlcatrazRigAtTheAuthoredCopPlacementProducesTheOriginalPackedInputs()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Sk8land (2005-10-1, DS - Final)",
            "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(path is null, "The American Sk8land cartridge is unavailable.");
        using var cart = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(cart);
        using var gob = cart.TryOpenNested(cart.FindByPath("vvobj/generated/gob/main.gob")!);
        Assert.NotNull(gob);
        var key = GobNames.Hash(@".\Level_Alcatraz_Visual.lights");
        Assert.Equal(0x484cff6eu, key);
        var data = gob.ReadEntry(Assert.Single(gob.Entries, entry => entry.Crc == key));
        Assert.Equal(1532, data.Length);
        Assert.True(NdsLevelLights.TryRead(data, out var rig));
        // Property row 42, tag 7, before the cop constructor ground-snaps Z. The
        // selector also accepts the post-snap origin provided by the caller.
        Assert.True(rig.TrySelect(3743627, -475830, -1317179, out var slots));
        Assert.Equal(
            [new NdsGxLight(0x3bdad581, 0x00006318), new NdsGxLight(0x79967ae5, 0x40006318),
                new NdsGxLight(null, 0x80000000), new NdsGxLight(null, 0xc0000000)], slots);
    }

    [Fact]
    public void EmptyPointTableSelectsTheTwoOriginalWhiteFallbackLights()
    {
        Assert.True(NdsLevelLights.TryRead(Header(0, 0, 0), out var rig));
        Assert.True(rig.TrySelect(-1000, 4000, -2000, out var slots));
        Assert.Equal(
            [new NdsGxLight(0x000001ff, 0x00007fff), new NdsGxLight(0x5ff00000, 0x40007fff),
                new NdsGxLight(null, 0x80000000), new NdsGxLight(null, 0xc0000000)], slots);
    }

    [Theory]
    [InlineData((2048 << 10) - 1, 0x3defu)] // Outside the volume, half-strength white (15/31).
    [InlineData(2048 << 10, 0x1ce7u)]       // On the plane the point's channels are attenuated to 7/31.
    [InlineData(4096 << 10, 0u)]            // The exact radius is excluded. The volume has no slot to attenuate.
    public void RadiusPlaneBoundariesAndOrderedAttenuationFollowTheSelector(int x, uint expectedColor)
    {
        Assert.True(NdsLevelLights.TryRead(PointAndVolume(), out var rig));
        Assert.True(rig.TrySelect(x, 0, 0, out var slots));
        Assert.Equal(new NdsGxLight(expectedColor == 0 ? null : 0x1ffu, expectedColor), slots[0]);
        Assert.Equal(new NdsGxLight(null, 0x40000000), slots[1]);
    }

    [Fact]
    public void InvalidPlaneRangeTruncationAndAmbiguousPriorityAreRefused()
    {
        var data = PointAndVolume();
        Assert.False(NdsLevelLights.TryRead(data.AsSpan(0, data.Length - 1), out _));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56), 1);
        Assert.False(NdsLevelLights.TryRead(data, out _));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56), 0);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(66), 1);
        Assert.True(NdsLevelLights.TryRead(data, out var rig));
        Assert.False(rig.TrySelect(2048 << 10, 0, 0, out var slots));
        Assert.Empty(slots);
    }

    private static byte[] PointAndVolume()
    {
        var data = Header(1, 1, 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), 4096); // radial range
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 0x7fff);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(34), 4096); // linear falloff to zero
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(38), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), 4096); // plane normal X
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(52), 2048);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(58), 1);  // one plane starting at zero
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(62), -2048);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(66), 2);    // applied after the point light
        return data;
    }

    private static byte[] Header(int points, int planes, int volumes)
    {
        var data = new byte[16 + points * 24 + planes * 16 + volumes * 12];
        "LOL\x02"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), points);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), planes);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), volumes);
        return data;
    }
}
