// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiCourseArtworkCatalogTests(TestPaths paths)
{
    [Fact]
    public void KeepsFirstAvailableImagePerOwnedLoaderAndResolvesOneUnnamedParent()
    {
        const uint direct = 0x1000;
        const uint inherited = 0x2000;
        const uint absent = 0x3000;
        const uint parent = 0x4000;
        var level = Key.HashLower("level");
        var image = Key.HashLower("image");
        using var qb = new MemoryStream();
        qb.Write(Convert.FromHexString("00000000000000001C0802041004080C0C0802041402040C10100C00"));
        WriteStruct(qb, 1, (level, absent), (image, 0x5555));
        WriteStruct(qb, 7, (level, direct), (image, 0x6666));
        WriteStruct(qb, 2, (level, direct), (image, 0x1111));
        WriteStruct(qb, 3, (level, direct), (image, 0x2222));
        WriteStruct(qb, parent, (level, inherited));
        WriteStruct(qb, 5, (0, parent), (image, 0x3333));
        WriteStruct(qb, 6, (level, 0x9999), (image, 0x4444));
        var length = (int)qb.Length;
        qb.Position = 4;
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)length);
        qb.Write(size);
        var path = "scripts/game/thdj_events/events_rio.qb.ngc";
        var entry = new ArchiveEntry
        {
            Name = "events_rio.qb.ngc",
            Directory = "scripts/game/thdj_events",
            Size = length,
            PakTypeHash = Key.HashLower(".qb"),
            PakAssetChecksum = Key.HashLower(path.Replace('/', '\\'))
        };

        var images = DhjWiiCourseArtworkCatalog.Read(qb, [entry],
            [Course(direct), Course(inherited), Course(absent)], new HashSet<uint> { 0x1111, 0x2222, 0x3333, 0x4444 },
            default);

        Assert.Equal(2, images.Count);
        Assert.Equal(0x1111u, images[direct]);
        Assert.Equal(0x3333u, images[inherited]);
        Assert.False(images.ContainsKey(absent));
        Assert.True(qb.CanRead);
    }

    [CorpusFact]
    public void OriginalEventScriptsCoverFortyNinePlayableHeads()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var package = Path.Combine(root, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(package), "The original Downhill Jam Wii install is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = Assert.IsType<DhjWiiNamedCourseCatalog>(DhjWiiNamedCourseCatalog.TryOpen(package, token));
        var images = catalog.ReadCourseArtwork(token);

        Assert.Equal(49, images.Count);
        Assert.Equal(0x46E96AC8u, images[catalog.Select("Z_EDN").LoadScriptChecksum]);
        Assert.Equal(0x5BA88E9Fu, images[catalog.Select("Z_EDNSR4").LoadScriptChecksum]);
        Assert.Equal(0x6FE0ED29u, images[catalog.Select("Z_SF").LoadScriptChecksum]);
        Assert.Equal(0x9B23EB11u, images[catalog.Select("Z_HKMR1").LoadScriptChecksum]);
        Assert.False(images.ContainsKey(catalog.Select("Z_CHIMR1").LoadScriptChecksum));
    }

    private static DhjWiiGhostCourse Course(uint loader) =>
        new("Example", "Z_Example", "", loader, 0, "", new ArchiveEntry(), new ArchiveEntry());

    private static void WriteStruct(Stream qb, uint key, params (uint Name, uint Value)[] fields)
    {
        var offset = (uint)qb.Position;
        var data = new byte[28 + 16 * fields.Length];
        WriteWord(data, 0, 0x00200A00);
        WriteWord(data, 4, key);
        WriteWord(data, 12, offset + 20);
        WriteWord(data, 20, 0x00000100);
        WriteWord(data, 24, offset + 28);
        for (var i = 0; i < fields.Length; i++)
        {
            var field = 28 + 16 * i;
            WriteWord(data, field, 0x008D0000);
            WriteWord(data, field + 4, fields[i].Name);
            WriteWord(data, field + 8, fields[i].Value);
            WriteWord(data, field + 12, i + 1 == fields.Length ? 0 : offset + (uint)field + 16);
        }
        qb.Write(data);
    }

    private static void WriteWord(byte[] bytes, int offset, uint word) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), word);
}
