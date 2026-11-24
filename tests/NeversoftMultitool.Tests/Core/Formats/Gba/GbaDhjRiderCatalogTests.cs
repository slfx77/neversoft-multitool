// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaDhjRiderCatalogTests(TestPaths paths)
{
    [Theory]
    [InlineData("00_rider.chr.gba", "Pro rider 00")]
    [InlineData("10_rider.chr.gba", "Custom rider 10")]
    [InlineData("23_RIDER.CHR.GBA", "Custom rider 23")]
    [InlineData("24_rider.chr.gba", null)]
    [InlineData("2_rider.chr.gba", null)]
    [InlineData("00_unrelated.chr.gba", null)]
    public void OriginalSlotsHaveStableDisplayNames(string basename, string? expected) =>
        Assert.Equal(expected, GbaDhjRiderCatalog.TryGetDisplayName(basename));

    [CorpusFact]
    public void TableOwnershipBoundsEachBodyAndPoseLibrary()
    {
        var path = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)", "Tony Hawk's Downhill Jam (USA).gba");
        Assert.SkipWhen(path is null, "The Downhill Jam GBA cartridge is unavailable.");
        var rom = File.ReadAllBytes(path);
        var riders = GbaDhjRiderCatalog.List(rom);
        Assert.Equal(Enumerable.Range(0, 24), riders.Select(r => r.Index));
        var resources = GbaDhjResources.Read(rom);
        foreach (var row in riders)
        {
            var model = resources[GbaDhjSkin.ModelResourceBase + 2 * row.Index];
            Assert.Equal(model.DataOffset + GbaDhjSkin.ModelHeaderInJbog, row.Model.HeaderOffset);
            Assert.Equal(model.DataOffset + model.Size + sizeof(uint), row.Model.EndOffset);
        }

        var poses = Assert.IsType<GbaDhjModel.PoseLibraryInfo>(GbaDhjRiderCatalog.ReadPoses(rom));
        Assert.Equal(94, poses.ClipCount);
        var archive = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
        using var owner = archive.FileSystem;
        var entry = Assert.Single(archive.Entries, member => member.FullName == riders[19].EntryName);
        var probes = GbaEmbeddedAnimationDiscovery.CreateProbes(new ArchiveAssetSource(archive, entry));
        Assert.Equal(poses.ClipCount, probes.Count);
        Assert.Equal(12, probes[79].FrameCount);
        Assert.Equal(11f / 30, probes[79].DurationSec);
        var firstBody = riders[0];
        var selector = rom.AsSpan(firstBody.RecordOffset, GbaDhjRiderCatalog.RecordSize).ToArray();
        Assert.Equal(0, GbaDhjRiderCatalog.TryResolve(rom, selector)!.Index);
        var firstPair = rom.AsSpan(firstBody.RecordOffset, 2 * GbaDhjRiderCatalog.RecordSize);
        firstPair.CopyTo(rom.AsSpan(riders[1].RecordOffset, firstPair.Length));
        Assert.Null(GbaDhjRiderCatalog.TryResolve(rom, selector));

        var poseEntry = firstBody.RecordOffset - GbaDhjRiderCatalog.RecordSize;
        var size = BinaryPrimitives.ReadInt32LittleEndian(rom.AsSpan(poseEntry + 4));
        BinaryPrimitives.WriteInt32LittleEndian(rom.AsSpan(poseEntry + 4), size - 1);
        Assert.Null(GbaDhjRiderCatalog.ReadPoses(rom));
    }
}
