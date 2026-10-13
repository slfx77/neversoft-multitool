using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Authored P8 body-part atlases, inclusive cells and pose-selection metadata.</summary>
public sealed class P8BodyFile
{
    private const int MaximumPixels = 16_777_216;

    private P8BodyFile(P8BodyData data, string cacheMode)
    {
        Data = data;
        CacheMode = cacheMode;
    }

    public P8BodyData Data { get; }
    public string CacheMode { get; }

    public static P8BodyFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar?.Type != ArchiveAssetType.Jar)
        {
            throw Invalid("Body-cell input must be an original P8 JAR.");
        }

        var canvases = jar.Entries.Where(entry => entry.FullName == "a.class").ToArray();
        if (canvases.Length != 1 || canvases[0].Size > 2 * 1024 * 1024)
        {
            throw Invalid("P8 body canvas is absent, duplicated or too large.");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(jar.ReadEntry(canvases[0])));
        var profile = P8BodySourceProfile.Find(hash);
        var resources = new Dictionary<int, byte[]>();
        var ids = new HashSet<int>();
        long archiveBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Name.StartsWith("res", StringComparison.Ordinal) ||
                !entry.Name.EndsWith(".raw", StringComparison.Ordinal) ||
                entry.Name.Length < 7 ||
                entry.Name.AsSpan(3, entry.Name.Length - 7).ContainsAnyExceptInRange('0', '9'))
            {
                continue;
            }

            if (entry.Size > 16 * 1024 * 1024 || (archiveBytes += entry.Size) > 16 * 1024 * 1024)
            {
                throw Invalid("P8 resource archives exceed the byte budget.");
            }

            using var archive = jar.TryOpenNested(entry, token);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                throw Invalid("Malformed P8 resource archive.");
            }

            foreach (var entryResource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entryResource.Name.Length < 12 || !int.TryParse(entryResource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 || !ids.Add(id))
                {
                    throw Invalid("P8 resource IDs are invalid or duplicated.");
                }

                if (id != profile.Base - 6 && id != profile.Base - 5 && id != profile.Base - 1)
                {
                    continue;
                }

                if (entryResource.Size > 2 * 1024 * 1024)
                {
                    throw Invalid("P8 body resource exceeds the byte budget.");
                }

                resources.Add(id, archive.ReadEntry(entryResource));
            }
        }

        byte[] Required(int delta)
        {
            return resources.TryGetValue(profile.Base + delta, out var data)
                ? data
                : throw Invalid($"P8 body resource {profile.Base + delta} is missing.");
        }

        return Parse(Required(-6), Required(-5), Required(-1), profile.Base, profile.CacheMode, token);
    }

    public static P8BodyFile Parse(byte[] lookup, byte[] metrics, byte[] atlasData, int resourceBase,
        string cacheMode = "runtime-rotations", CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (resourceBase is < 6 or > 255 || lookup.Length > 2 * 1024 * 1024 ||
            metrics.Length > 2 * 1024 * 1024 || atlasData.Length > 2 * 1024 * 1024 ||
            cacheMode is not ("runtime-rotations" or "cached-rotations" or "cached-sheet"))
        {
            throw Invalid("P8 body resources or cache mode exceed supported bounds.");
        }

        var lookupCursor = new Cursor(lookup);
        var offsets = Enumerable.Range(0, 30).Select(_ => lookupCursor.Word()).ToArray();
        var components = new List<P8BodyComponent>();
        for (var index = 0; index < 26; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = lookupCursor.Position;
            var part = lookupCursor.Byte();
            var flags = lookupCursor.Byte();
            if (part >= 15 || flags > 3)
            {
                throw Invalid("Unsupported P8 body component selector or flags.");
            }

            var direction = Pair();
            var bend = (flags & 1) != 0 ? Pair() : null;
            var extent = (flags & 2) != 0 ? Pair() : null;
            components.Add(new P8BodyComponent(index, offset, part, flags, direction, bend, extent));

            P8BodyJointPair Pair()
            {
                var first = lookupCursor.Byte();
                var second = lookupCursor.Byte();
                if (first >= 25 || second >= 25)
                {
                    throw Invalid("P8 body component joint exceeds the 25-joint pose.");
                }

                return new P8BodyJointPair(first, second);
            }
        }

        lookupCursor.End();
        var groups = new List<P8BodyGroup>();
        var atlases = new List<P8BodyAtlas>();
        var cursor = new Cursor(atlasData);
        var pixels = 0;
        for (var plane = 0; plane < 2; plane++)
        {
            for (var part = 0; part < 15; part++)
            {
                token.ThrowIfCancellationRequested();
                var lookupOffset = part * 4 + plane * 2;
                var metricGroup = offsets[part * 2 + plane];
                var metricCursor = new Cursor(metrics, metricGroup);
                var count = metricCursor.Byte();
                if (count > 64 || atlases.Count + count > 1024)
                {
                    throw Invalid("P8 body variants exceed the record budget.");
                }

                groups.Add(new P8BodyGroup(plane, part, lookupOffset, metricGroup, count));
                for (var variant = 0; variant < count; variant++)
                {
                    token.ThrowIfCancellationRequested();
                    var metricOffset = metricCursor.Position;
                    var rotations = metricCursor.Byte();
                    var cellCount = metricCursor.Byte();
                    var length = metricCursor.Word();
                    var bend = (sbyte)metricCursor.Byte();
                    var extent = metricCursor.Byte();
                    if (cellCount > 31 || rotations != cellCount * 4)
                    {
                        throw Invalid("Unsupported P8 body rotation/cell count.");
                    }

                    var recordOffset = cursor.Position;
                    var rectangles = new List<P8BodyRectangle>();
                    for (var index = 0; index < cellCount; index++)
                    {
                        var rectangleOffset = cursor.Position;
                        var left = cursor.Byte();
                        var top = cursor.Byte();
                        var right = cursor.Byte();
                        var bottom = cursor.Byte();
                        if (right < left || bottom < top)
                        {
                            throw Invalid("Inverted P8 body crop rectangle.");
                        }

                        rectangles.Add(new P8BodyRectangle(rectangleOffset, left, top, right, bottom));
                    }

                    var encodedLength = cursor.Word();
                    var imageOffset = cursor.Position;
                    var encoded = cursor.Take(encodedLength);
                    var cells = new List<P8BodyCell>();
                    var width = 0;
                    var height = 0;
                    var cellWidth = 0;
                    var paletteZeroColor = 0;
                    byte[] rgba = [];
                    if (encodedLength != 0)
                    {
                        if (cellCount == 0)
                        {
                            throw Invalid("P8 body atlas has no physical cells.");
                        }

                        var image = InfospaceImageBank.DecodeImage(encoded, imageOffset, MaximumPixels - pixels);
                        width = image.Width;
                        height = image.Height;
                        rgba = image.Pixels;
                        paletteZeroColor = (encoded[5] << 16) | (encoded[6] << 8) | encoded[7];
                        pixels += width * height;
                        cellWidth = width / cellCount; // Native floor division; padding is authored.
                        if (cellWidth == 0)
                        {
                            throw Invalid("P8 body atlas is narrower than its cell count.");
                        }

                        for (var index = 0; index < rectangles.Count; index++)
                        {
                            token.ThrowIfCancellationRequested();
                            var rectangle = rectangles[index];
                            if (rectangle.Right >= cellWidth || rectangle.Bottom >= height)
                            {
                                throw Invalid("P8 body crop lies outside its logical cell.");
                            }

                            var w = rectangle.Right + 1 - rectangle.Left;
                            var h = rectangle.Bottom + 1 - rectangle.Top;
                            if (w * h > MaximumPixels - pixels)
                            {
                                throw Invalid("P8 body decoded-pixel budget exceeded.");
                            }

                            pixels += w * h;
                            var crop = new byte[w * h * 4];
                            for (var y = 0; y < h; y++)
                            {
                                token.ThrowIfCancellationRequested();
                                rgba.AsSpan(((rectangle.Top + y) * width + index * cellWidth + rectangle.Left) * 4, w * 4)
                                    .CopyTo(crop.AsSpan(y * w * 4));
                            }

                            var orientations = new List<P8BodyOrientation>();
                            for (var turn = 0; turn < 4; turn++)
                            {
                                var (dx, dy) = turn switch
                                {
                                    0 => (rectangle.Left, rectangle.Top),
                                    1 => (height - rectangle.Bottom - 1, rectangle.Left),
                                    2 => (cellWidth - rectangle.Right - 1, height - rectangle.Bottom - 1),
                                    _ => (rectangle.Top, cellWidth - rectangle.Right - 1)
                                };
                                orientations.Add(new P8BodyOrientation(index + turn * cellCount, turn * 90,
                                    turn % 2 == 0 ? w : h,
                                    turn % 2 == 0 ? h : w, dx - (cellWidth >> 1), dy - (height >> 1),
                                    turn % 2 == 0 ? cellWidth : height, turn % 2 == 0 ? height : cellWidth));
                            }

                            cells.Add(new P8BodyCell(index, w, h, $"{Directory(plane, part, variant)}/cell_{index:D2}.png",
                                Hash(crop), orientations, crop));
                        }
                    }

                    atlases.Add(new P8BodyAtlas(plane, part, variant, metricOffset, rotations, cellCount, length, bend,
                        extent,
                        resourceBase - 1, recordOffset, imageOffset, encodedLength, width, height, cellWidth,
                        paletteZeroColor, encodedLength != 0 && paletteZeroColor == 0xff00ff,
                        encodedLength == 0 ? null : $"{Directory(plane, part, variant)}/atlas.png",
                        encodedLength == 0 ? null : Hash(rgba), rectangles, cells, rgba));
                }
            }
        }

        cursor.End();
        return new P8BodyFile(new P8BodyData(resourceBase, groups, components, atlases), cacheMode);
    }

    private static string Directory(int plane, int part, int variant)
    {
        return $"plane_{plane}/part_{part:D2}/variant_{variant:D2}";
    }

    private static string Hash(byte[] pixels)
    {
        return Convert.ToHexStringLower(SHA256.HashData(pixels));
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException(message);
    }

    private sealed class Cursor(byte[] data, int position = 0)
    {
        public int Position { get; private set; } = position;

        public byte Byte()
        {
            return Take(1)[0];
        }

        public int Word()
        {
            return BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        }

        public ReadOnlySpan<byte> Take(int count)
        {
            if (Position < 0 || Position > data.Length || count < 0 || count > data.Length - Position)
            {
                throw Invalid("Truncated P8 body resource.");
            }

            var span = data.AsSpan(Position, count);
            Position += count;
            return span;
        }

        public void End()
        {
            if (Position != data.Length)
            {
                throw Invalid("Trailing P8 body resource bytes.");
            }
        }
    }
}
