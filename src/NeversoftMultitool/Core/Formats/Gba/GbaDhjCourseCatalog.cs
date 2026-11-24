using System.Buffers.Binary;
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Resolves retail Downhill Jam course records against the original paired resources.</summary>
internal static class GbaDhjCourseCatalog
{
    // The retail loader reads the texture followed by its polygon course, starting at 0xEC/0xED.
    private const int FirstTextureId = 0xEC;
    private const int CourseCount = 11;

    internal static string DisplayName(int index) => string.Create(CultureInfo.InvariantCulture, $"Course {index:D2}");

    internal static string EntryName(int index) =>
        string.Create(CultureInfo.InvariantCulture, $"levels/{index:D2}_course{GbaLevelCarver.LevelSuffix}");

    internal static bool TryGetIndex(string entryName, out int index)
    {
        const string suffix = "_course" + GbaLevelCarver.LevelSuffix;
        if (entryName.Length == 2 + suffix.Length && entryName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(entryName.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out index) &&
            index < CourseCount) return true;
        index = -1;
        return false;
    }

    internal static bool LooksLikeRecord(ReadOnlySpan<byte> record)
    {
        if (record.Length != GbaDhjCourse.HeaderSize) return false;
        var vertices = Word(record, 0);
        var faces = Word(record, 4);
        var centre = Word(record, 8);
        var objects = Word(record, 0x1C);
        var collision = Word(record, 0x18);
        var left = Word(record, 0x10);
        var right = Word(record, 0x14);
        return vertices is > GbaDhjCourse.HeaderSize and <= 0x20000 &&
               (vertices - GbaDhjCourse.HeaderSize) % GbaDhjCourse.ChunkRecordSize == 0 &&
               vertices < faces && faces < centre && centre < collision && collision < objects &&
               objects < left && left < right && right <= 0x800000 && Word(record, 0x0C) is > 0 and <= 4096;
    }

    internal static List<GbaDhjCourse.CourseInfo> List(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!GbaDhjCourse.IsDownhillJam(rom)) return [];
        var resources = GbaDhjResources.Read(rom);
        var courses = new List<GbaDhjCourse.CourseInfo>(CourseCount);
        for (var index = 0; index < CourseCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var textureId = FirstTextureId + 2 * index;
            if (textureId + 1 >= resources.Count) break;
            var texture = resources[textureId];
            var course = resources[textureId + 1];
            if (texture.IsCompressed || course.IsCompressed || course.Size < GbaDhjCourse.HeaderSize ||
                texture.Size < GbaDhjCourse.TextureHeaderSize || texture.DataOffset + texture.Size != course.DataOffset)
                continue;

            var header = rom.Slice(texture.DataOffset, 8);
            var pages = BinaryPrimitives.ReadUInt16LittleEndian(header);
            if (pages is 0 or > GbaDhjCourse.MaximumTexturePages ||
                BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != GbaDhjCourse.TexturePageDimension ||
                Word(header, 4) != 0x00450000 ||
                GbaDhjCourse.TextureHeaderSize + pages * GbaDhjCourse.TexturePageSize != texture.Size)
                continue;

            var end = course.DataOffset + course.Size;
            var layout = GbaDhjCourse.TryReadLayout(rom[..end], course.DataOffset, index);
            if (layout is not null && layout.EndOffset == end)
                courses.Add(layout with { TextureOffset = texture.DataOffset, TexturePageCount = pages });
        }
        return courses;
    }

    internal static GbaDhjCourse.CourseInfo? TryResolve(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!LooksLikeRecord(record)) return null;
        GbaDhjCourse.CourseInfo? match = null;
        foreach (var course in List(rom, token))
        {
            if (!rom.Slice(course.HeaderOffset, record.Length).SequenceEqual(record)) continue;
            if (match is not null) return null;
            match = course;
        }
        if (match is null) return null;
        var validated = GbaDhjCourse.TryReadCourse(rom[..match.EndOffset], match.HeaderOffset, match.Index, token);
        return validated == match ? validated : null;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
