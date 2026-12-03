using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skeleton;

public sealed class ThawWiiSkeletonFileTests(TestPaths paths)
{
    private const string DownhillJamWii = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
    private const uint SkeletonType = 0x7330095C;
    private const uint WildSkeleton = 0x1629E8F4;
    private const uint ReferenceSkeleton = 0x39937D56;

    [Fact]
    public async Task RetailWiiSkeletons_MapReferenceBonesAndRejectNonUnitBindRotation()
    {
        var sampleDirectory = paths.SampleBuildsDir;
        Assert.SkipWhen(sampleDirectory is null, "Sample builds not available");
        var archivePath = Path.Combine(sampleDirectory, paths.ResolveBuildName(DownhillJamWii),
            "worlds", "Global", "global.pak.ngc");
        Assert.SkipWhen(!File.Exists(archivePath), "Downhill Jam Wii global.pak.ngc not present");

        var token = TestContext.Current.CancellationToken;
        await using var archive = File.OpenRead(archivePath);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(archive, token);
        var wildBytes = await ReadSkeletonAsync(archive, entries, WildSkeleton, token);
        var referenceBytes = await ReadSkeletonAsync(archive, entries, ReferenceSkeleton, token);
        var wild = ThawSkeletonFile.TryParseWii(wildBytes);
        var reference = ThawSkeletonFile.TryParseWii(referenceBytes);

        Assert.NotNull(wild);
        Assert.NotNull(reference);
        Assert.Equal(62, wild.Bones.Length);
        Assert.Equal(52, reference.Bones.Length);
        var map = SkaQbKeyBoneMap.Create(reference, wild);
        Assert.Equal(52, map.MappedBoneCount);

        var rotationsOffset = checked((int)BinaryPrimitives.ReadUInt32BigEndian(wildBytes.AsSpan(0x30)));
        BinaryPrimitives.WriteSingleBigEndian(wildBytes.AsSpan(rotationsOffset), 2f);
        Assert.Null(ThawSkeletonFile.TryParseWii(wildBytes));
    }

    private static async Task<byte[]> ReadSkeletonAsync(
        Stream archive,
        IReadOnlyList<ArchiveEntry> entries,
        uint checksum,
        CancellationToken token)
    {
        var entry = Assert.Single(entries, record =>
            record.PakTypeHash == SkeletonType && record.PakAssetChecksum == checksum);
        var data = new byte[checked((int)entry.Size)];
        archive.Position = entry.Offset;
        await archive.ReadExactlyAsync(data, token);
        return data;
    }
}
