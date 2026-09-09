using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>The five-level Project 8 resource family, including authored visual layers and traversal paths.</summary>
public sealed class P8SceneFile
{
    private P8SceneFile()
    {
    }

    public int ResourceBase { get; private init; }
    public int ViewportWidth { get; private init; }
    public int ViewportHeight { get; private init; }
    public int Projection { get; private init; }
    public int CachedSlopeCellSize { get; private init; }
    public IReadOnlyList<P8GeneratedSlopeImage> GeneratedSlopeImages { get; private init; } = [];
    public IReadOnlyList<P8LayerScale> Scales { get; private init; } = [];
    public IReadOnlyList<bool> EnabledLayers { get; private init; } = [];
    public IReadOnlyList<P8ObjectType> ObjectTypes { get; private init; } = [];
    public IReadOnlyList<P8SceneImage> Images { get; private init; } = [];
    public IReadOnlyList<P8Environment> Environments { get; private init; } = [];
    public IReadOnlyList<P8Level> Levels { get; private init; } = [];

    public static P8SceneFile Read(string path)
    {
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar?.Type != ArchiveAssetType.Jar)
        {
            throw Invalid("Scene input must be the original P8 JAR.");
        }

        var canvases = jar.Entries.Where(entry => entry.FullName == "a.class").ToArray();
        if (canvases.Length != 1)
        {
            throw Invalid("P8 canvas class is missing or duplicated.");
        }

        var canvas = canvases[0];
        if (canvas.Size > 2 * 1024 * 1024)
        {
            throw Invalid("P8 canvas exceeds the class byte budget.");
        }

        var canvasBytes = jar.ReadEntry(canvas);
        var metrics = P8CanvasMetrics.Read(canvasBytes);
        // Resource layout does not establish the slope raster path. Select only
        // inspected classes, retaining the authored procedural tile constant.
        var canvasHash = Convert.ToHexStringLower(SHA256.HashData(canvasBytes));
        var (slopeCell, individualImages) = canvasHash switch
        {
            "2e96067c7d9aaf40683b949644559909b286db4f9d042cc1c02b0f9def76094b" => (44, false),
            "95b10058f0b28043fef8ba97302728bdc657bfc0eef4c6d5114a60d2a8468585" => (16, false),
            "5c8607cf8bfdc86d0ff65f2abe9844fa9f27c74c6a21650ed3f57494c5821d54" => (12, true),
            "79aca88897fdb36f4e3e34a0e9e948aab0d65a2c55ebb9881a931ababf6b5552" or
                "5ff6d79fc72f9d9f3bead274d5f500087a7e9cff1d32baa8c9e599a4b0c6570b" or
                "f55f9ac7045a5b3193918312f9e5c5455be826406d76d11ef2114084f1c8b522" => (16, true),
            "a7698b2f0525018f6bad41adac7b6c036f2c44e8e50ef7580128a86736e495f8" or
                "07fa02f6f773afb04f66a3a2eefa085e0edf1d57bbe6565112a43a99c01d21d7" or
                "e510183786ebd8e2ee6d12dad8573de2d42ab925d26c3ca96650f22bcd06c192" => (22, true),
            _ => (0, false)
        };
        var reduced = slopeCell != 0 || canvasHash is
            "3db601de0e64d9724f457639ead4415e4d2743785d0ca8dfc68b9f8f22efc81a" or
            "b6b1a5afe99793d31fde34e7d45bd735807ade7575ad8ad81d6ee2290dda4063";
        var resources = new Dictionary<int, byte[]>();
        long retained = 0;
        long archiveBytes = 0;
        foreach (var entry in jar.Entries)
        {
            if (!entry.Name.StartsWith("res", StringComparison.Ordinal) ||
                !entry.Name.EndsWith(".raw", StringComparison.Ordinal) ||
                entry.Name.Length < 7 ||
                entry.Name.AsSpan(3, entry.Name.Length - 7).ContainsAnyExceptInRange('0', '9'))
            {
                continue;
            }

            if (entry.Size > 16 * 1024 * 1024 || (archiveBytes += entry.Size) > 16 * 1024 * 1024)
            {
                throw Invalid("P8 nested archives exceed the retained byte budget.");
            }

            using var archive = jar.TryOpenNested(entry);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                continue;
            }

            foreach (var resource in archive.Entries)
            {
                if (resource.Size > 2 * 1024 * 1024 || (retained += resource.Size) > 16 * 1024 * 1024)
                {
                    throw Invalid("P8 resources exceed the retained byte budget.");
                }

                if (resource.Name.Length < 12 || !int.TryParse(resource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 ||
                    !resources.TryAdd(id, archive.ReadEntry(resource)))
                {
                    throw Invalid("P8 resource IDs are missing or duplicated.");
                }
            }
        }

        return ParseCore(resources, metrics.Width, metrics.Height, metrics.Projection, reduced, slopeCell,
            individualImages);
    }

    public static P8SceneFile Parse(IReadOnlyDictionary<int, byte[]> resources, int viewportWidth, int viewportHeight,
        int projection)
    {
        return ParseCore(resources, viewportWidth, viewportHeight, projection, false, 0, false);
    }

    private static P8SceneFile ParseCore(IReadOnlyDictionary<int, byte[]> resources, int viewportWidth,
        int viewportHeight,
        int projection, bool reduced, int slopeCell, bool individualImages)
    {
        if (viewportWidth is < 64 or > 640 || viewportHeight is < 64 or > 640)
        {
            throw Invalid("Unsupported P8 viewport.");
        }

        if (projection is < 1000 or > 30000 || resources.Count > 256 || resources.Any(pair =>
                pair.Key is < 0 or > 255 ||
                pair.Value.Length > 2 * 1024 * 1024) ||
            resources.Sum(pair => (long)pair.Value.Length) > 16 * 1024 * 1024)
        {
            throw Invalid("P8 resources or projection exceed supported bounds.");
        }

        var levelTableRelative = reduced ? 11 : 16;
        var candidates = resources.Where(pair => pair.Value.Length == 20).Where(pair =>
        {
            var first = I32(pair.Value, 0);
            return first is >= 0 and <= 222 && pair.Key == first + levelTableRelative &&
                   Enumerable.Range(0, 5).All(index => I32(pair.Value, index * 4) == first + index) &&
                   resources.TryGetValue(first + levelTableRelative - 1, out var layers) && layers.Length == 100 &&
                   resources.TryGetValue(first + levelTableRelative + 1, out var scales) && scales.Length == 24;
        }).ToArray();
        if (candidates.Length != 1)
        {
            throw Invalid("This package does not have the supported five-level P8 resource layout.");
        }

        var baseId = I32(candidates[0].Value, 0);

        byte[] Required(int relative)
        {
            var mapped = (reduced, relative, individualImages) switch
            {
                (false, _, _) => relative,
                (_, 15, _) => 10,
                (_, 17, _) => 12,
                (_, 18, _) => 13,
                (_, 19, _) => 14,
                (_, 30, true) => 106,
                (_, 30, _) => 23,
                (_, 31, _) => 24,
                (_, 32, true) => 107,
                (_, 32, _) => 25,
                (_, 33, true) => 108,
                (_, 33, _) => 26,
                _ => relative
            };
            return resources.TryGetValue(baseId + mapped, out var data) && data.Length <= 2 * 1024 * 1024
                ? data
                : throw Invalid($"P8 resource {baseId + mapped} is missing or too large.");
        }

        var bankIds = IntArray(Required(30), 10);
        var tableIds = individualImages ? [] : IntArray(Required(31), 10);
        if (reduced && !individualImages && (bankIds[0] != -1 || tableIds[0] != -1))
        {
            throw Invalid("Reduced P8 scenes must explicitly omit the layer-zero image bank.");
        }

        if (individualImages && (!resources.TryGetValue(bankIds[0], out var zeroLayer) || zeroLayer.Length != 12 ||
                                 IntArray(zeroLayer, 3).Any(id => id != -1)))
        {
            throw Invalid("Individual-image P8 scenes must explicitly retain three absent layer-zero references.");
        }

        var images = new List<P8SceneImage>();
        var pixels = 0;
        for (var slot = 0; slot < 10; slot++)
        {
            if (individualImages)
            {
                if (bankIds[slot] == -1)
                {
                    continue;
                }

                if (!resources.TryGetValue(bankIds[slot], out var identifiers) || (identifiers.Length & 3) != 0 ||
                    identifiers.Length > 16_384)
                {
                    throw Invalid("P8 individual image reference list is absent or exceeds logical-image bounds.");
                }

                for (var frame = 0; frame < identifiers.Length / 4; frame++)
                {
                    var id = I32(identifiers, frame * 4);
                    if (id == -1)
                    {
                        images.Add(new P8SceneImage(slot, frame, -1, 0, 0, 0, 0, []));
                        continue;
                    }

                    if (!resources.TryGetValue(id, out var encoded) || encoded.Length < 2 ||
                        U16(encoded, 0) != encoded.Length - 2)
                    {
                        throw Invalid("P8 individual image resource is missing or has an inconsistent record length.");
                    }

                    if (encoded.Length == 2)
                    {
                        // A real 00 00 resource is an explicit native empty image,
                        // distinct from a -1 entry that references no resource.
                        images.Add(new P8SceneImage(slot, frame, id, 0, 0, 0, 0, []));
                        continue;
                    }

                    var decoded = InfospaceImageBank.DecodeImage(encoded.AsSpan(2), 0, 16_777_216 - pixels);
                    pixels += decoded.Width * decoded.Height;
                    images.Add(new P8SceneImage(slot, frame, id, 0, decoded.EncodedLength, decoded.Width,
                        decoded.Height, decoded.Pixels));
                }

                continue;
            }

            if (bankIds[slot] == -1 && tableIds[slot] == -1)
            {
                continue;
            }

            if (!resources.TryGetValue(bankIds[slot], out var bank) ||
                !resources.TryGetValue(tableIds[slot], out var table))
            {
                throw Invalid("P8 logical image bank/table pair is incomplete.");
            }

            if ((table.Length & 1) != 0 || table.Length > 8192 || bank.Length > 2 * 1024 * 1024 ||
                (table.Length == 0 && bank.Length != 0) || (table.Length != 0 && U16(table, 0) != 0))
            {
                throw Invalid("P8 image offset table is inconsistent.");
            }

            for (var frame = 0; frame < table.Length / 2; frame++)
            {
                var start = U16(table, frame * 2);
                var end = frame + 1 < table.Length / 2 ? U16(table, frame * 2 + 2) : bank.Length;
                if (start > end || end > bank.Length)
                {
                    throw Invalid("P8 image offsets are outside their bank.");
                }

                if (start == end)
                {
                    images.Add(new P8SceneImage(slot, frame, bankIds[slot], start, 0, 0, 0, []));
                    continue;
                }

                if (end - start < 2 || U16(bank, start) != end - start - 2)
                {
                    throw Invalid("P8 logical image record length is inconsistent.");
                }

                var image = InfospaceImageBank.DecodeImage(bank.AsSpan(start + 2, end - start - 2), start,
                    16_777_216 - pixels);
                pixels += image.Width * image.Height;
                images.Add(new P8SceneImage(slot, frame, bankIds[slot], start, image.EncodedLength,
                    image.Width, image.Height, image.Pixels));
            }
        }

        var types = ReadTypes(Required(19));
        var generatedSlopes = new List<P8GeneratedSlopeImage>();
        if (slopeCell != 0)
        {
            var logicalImages = images.ToDictionary(image => (image.Slot, image.Id));
            foreach (var type in types.Where(type => (type.Flags & 2) != 0))
            {
                if (!logicalImages.TryGetValue((type.Layer, type.Id), out var image))
                {
                    throw Invalid("P8 procedural slope references an absent logical slot.");
                }

                if (!image.Missing)
                {
                    continue; // The native generator preserves an already populated cache slot.
                }

                var generated = P8GeneratedSlopeImage.Create(type, baseId + 14, slopeCell, 16_777_216 - pixels);
                pixels += generated.Width * generated.Height;
                generatedSlopes.Add(generated);
            }
        }

        var layerFlags = Required(32);
        if (layerFlags.Length != 6 || layerFlags.Skip(1).Any(value => value > 1))
        {
            throw Invalid("Unsupported P8 layer flags.");
        }

        var scaleBytes = Required(17);
        var scales = Enumerable.Range(0, 6)
            .Select(index => new P8LayerScale(S16(scaleBytes, index * 4), S16(scaleBytes, index * 4 + 2))).ToArray();
        if (scales.Skip(1).Any(scale => scale.X <= 0 || scale.Y <= 0))
        {
            throw Invalid("P8 layer projection has a zero or negative divisor.");
        }

        var colors = Required(18);
        if (colors.Length == 0 || colors.Length % 6 != 0 || colors.Length > 768)
        {
            throw Invalid("P8 environment colors are malformed.");
        }

        var environments = ReadEnvironments(Required(33), colors, types, viewportWidth);
        var levels = new List<P8Level>();
        var layerIds = IntArray(Required(15), 25);
        if (reduced && Enumerable.Range(0, 25).Any(index => layerIds[index] !=
                                                            (index % 5 == 2 ? baseId + 5 + index / 5 : -1)))
        {
            throw Invalid("Reduced P8 scenes must explicitly reference only the five layer-two placement resources.");
        }

        var shapeOffsets = Required(-3);
        var shapes = Required(-2);
        if ((shapeOffsets.Length & 1) != 0 || shapeOffsets.Length > 506)
        {
            throw Invalid("P8 path shape offset table is malformed.");
        }

        for (var level = 0; level < 5; level++)
        {
            var data = Required(level);
            if (data.Length < 4 || data[2] is 0 or > 32 || data[3] >= environments.Count)
            {
                throw Invalid("P8 level header is malformed.");
            }

            var headerLength = 4 + data[2] * 8;
            Require(data, 0, headerLength);
            var strips = new List<P8PathStrip>();
            var lastEnd = headerLength;
            for (var strip = 0; strip < data[2]; strip++)
            {
                var bounds = Enumerable.Range(0, 4).Select(index => U16(data, 4 + strip * 8 + index * 2)).ToArray();
                if (bounds[0] != lastEnd || bounds.Zip(bounds.Skip(1)).Any(pair => pair.First > pair.Second) ||
                    bounds[3] > data.Length)
                {
                    throw Invalid("P8 path section offsets are inconsistent.");
                }

                var segments = ReadSegments(data, bounds[0], bounds[1], shapeOffsets, shapes);
                if ((bounds[2] - bounds[1]) % 5 != 0)
                {
                    throw Invalid("P8 interval section is truncated.");
                }

                var intervals = new List<P8PathInterval>();
                for (var offset = bounds[1]; offset < bounds[2]; offset += 5)
                {
                    intervals.Add(new P8PathInterval(offset, data[offset], U16(data, offset + 1) * 50,
                        U16(data, offset + 3) * 50));
                }

                var events = new List<P8PathEvent>();
                for (var offset = bounds[2]; offset < bounds[3];)
                {
                    Require(data, offset, 4, bounds[3]);
                    var kind = data[offset];
                    var length = kind switch
                    {
                        0 or 1 or 4 => 5 + At(data, offset + 4, bounds[3]),
                        2 or 3 => 5,
                        5 => 6,
                        _ => 4
                    };
                    Require(data, offset, length, bounds[3]);
                    events.Add(new P8PathEvent(offset, kind, U16(data, offset + 1) * 50, data[offset + 3] * 50,
                        Convert.ToHexStringLower(data.AsSpan(offset + 4, length - 4))));
                    offset += length;
                }

                strips.Add(new P8PathStrip(strip, bounds, segments, intervals, events));
                lastEnd = bounds[3];
            }

            if (lastEnd != data.Length)
            {
                throw Invalid("P8 level has unexplained trailing data.");
            }

            var placements = new List<P8Placement>();
            for (var layer = 0; layer < 5; layer++)
            {
                var id = layerIds[level * 5 + layer];
                if (id == -1)
                {
                    continue;
                }

                if (!resources.TryGetValue(id, out var bytes))
                {
                    throw Invalid($"P8 placement resource {id} is missing.");
                }

                var layerTypes = types.Where(type => type.Layer == layer).ToArray();
                for (var offset = 0; offset < bytes.Length;)
                {
                    Require(bytes, offset, 5);
                    var identifier = bytes[offset];
                    var typeId = identifier & 127;
                    if (typeId >= layerTypes.Length || layerTypes[typeId].Missing)
                    {
                        throw Invalid("P8 placement references an absent object definition.");
                    }

                    var flags = layerTypes[typeId].Flags;
                    var coordinateBytes = (identifier >> 7) + 1;
                    var length = 5 + ((flags & 1) != 0 ? coordinateBytes * 2 : 0);
                    Require(bytes, offset, length);
                    var width = 0;
                    var height = 0;
                    if ((flags & 1) != 0)
                    {
                        width = coordinateBytes == 1
                            ? bytes[offset + 5] * 10
                            : U16(bytes, offset + 5) * 10;
                        height = coordinateBytes == 1
                            ? bytes[offset + 6] * 10
                            : U16(bytes, offset + 7) * 10;
                    }
                    placements.Add(new P8Placement(layer, id, offset, typeId, identifier, U16(bytes, offset + 1) * 10,
                        U16(bytes, offset + 3) * 10, width, height));
                    offset += length;
                }
            }

            levels.Add(new P8Level(level, baseId + level, U16(data, 0) * 50, data[3], strips, placements));
        }

        return new P8SceneFile
        {
            ResourceBase = baseId,
            ViewportWidth = viewportWidth,
            ViewportHeight = viewportHeight,
            Projection = projection,
            CachedSlopeCellSize = slopeCell,
            GeneratedSlopeImages = generatedSlopes,
            Scales = scales,
            EnabledLayers = layerFlags.Skip(1).Select(value => value == 1).ToArray(),
            ObjectTypes = types,
            Images = images,
            Environments = environments,
            Levels = levels
        };
    }

    private static List<P8ObjectType> ReadTypes(byte[] data)
    {
        Require(data, 0, 10);
        var result = new List<P8ObjectType>();
        for (var layer = 0; layer < 5; layer++)
        {
            var offset = U16(data, layer * 2);
            if (offset < 10)
            {
                throw Invalid("P8 object group overlaps its header.");
            }

            var count = At(data, offset);
            if (count > 127)
            {
                throw Invalid("P8 object group has too many definitions.");
            }

            Require(data, offset + 1, count * 2);
            for (var id = 0; id < count; id++)
            {
                var definition = U16(data, offset + 1 + id * 2);
                if (definition == 0)
                {
                    result.Add(new P8ObjectType(layer, id, 0, true, 0, 0, 0, 1, 0));
                    continue;
                }

                var flags = At(data, definition);
                if ((flags & ~7) != 0)
                {
                    throw Invalid("Unsupported P8 object flags.");
                }

                var length = flags switch
                {
                    _ when (flags & 4) != 0 => 6,
                    _ when (flags & 2) != 0 => 5,
                    _ when (flags & 1) != 0 => 4,
                    _ => 1
                };
                Require(data, definition, length);
                result.Add(new P8ObjectType(layer, id, definition, false, flags,
                    (flags & 1) != 0 ? Rgb(data, definition + 1) : 0,
                    (flags & 2) != 0 ? (sbyte)data[definition + 4] * 5 : 0,
                    (flags & 4) != 0 ? Math.Max(1, (int)data[definition + 4]) : 1,
                    (flags & 4) != 0 ? (sbyte)data[definition + 5] : 0));
            }
        }

        return result;
    }

    private static List<P8Environment> ReadEnvironments(byte[] data, byte[] colors, IReadOnlyList<P8ObjectType> types,
        int viewportWidth)
    {
        var count = colors.Length / 6;
        Require(data, 0, count * 2);
        var result = new List<P8Environment>();
        for (var index = 0; index < count; index++)
        {
            var offset = U16(data, index * 2);
            if (offset < count * 2)
            {
                throw Invalid("P8 environment overlaps its header.");
            }

            var displayLayer = At(data, offset);
            var sourceLayer = At(data, offset + 1);
            if (displayLayer >= 5 || sourceLayer >= 5)
            {
                throw Invalid("P8 decoration layer is invalid.");
            }

            var definitions = types.Count(type => type.Layer == sourceLayer);
            Require(data, offset + 2, definitions * 2);
            var patterns = new List<P8DecorationPattern>();
            for (var id = 0; id < definitions; id++)
            {
                var pattern = U16(data, offset + 2 + id * 2);
                if (pattern == 0)
                {
                    continue;
                }

                var period = U16(data, pattern);
                var parts = At(data, pattern + 2);
                if ((period * viewportWidth) >> 8 <= 0 || parts > 127)
                {
                    throw Invalid("P8 decoration period/count is invalid.");
                }

                Require(data, pattern + 3, parts * 3);
                var entries = Enumerable.Range(0, parts).Select(part => new P8DecorationPart(
                        data[pattern + 3 + part * 3], data[pattern + 4 + part * 3],
                        (sbyte)data[pattern + 5 + part * 3]))
                    .ToArray();
                patterns.Add(new P8DecorationPattern(id, pattern, period, entries));
            }

            result.Add(new P8Environment(index, Rgb(colors, index * 6), Rgb(colors, index * 6 + 3), displayLayer,
                sourceLayer, patterns));
        }

        return result;
    }

    private static List<P8PathSegment> ReadSegments(byte[] data, int begin, int end, byte[] offsets, byte[] shapes)
    {
        var result = new List<P8PathSegment>();
        var position = begin;
        var lastDistance = 0;
        var lastX = 0;
        var lastY = 0;

        int Byte()
        {
            return At(data, position++, end);
        }

        int Word()
        {
            var value = Byte() << 8;
            return value | Byte();
        }

        int Delta()
        {
            var value = (int)(sbyte)Byte();
            if ((value & 1) == 0)
            {
                return value >> 1;
            }

            value = ((value & 254) << 7) | Byte();
            return (value & 16384) != 0 ? value - 32768 : value;
        }

        while (position < end)
        {
            var start = position;
            var shape = Byte();
            var flags = Byte();
            var repeat = (flags >> 6) + 1;
            var shapeOffset = shape >= 3 ? U16(offsets, (shape - 3) * 2) : -1;
            if (shapeOffset >= 0)
            {
                Require(shapes, shapeOffset, 3);
            }

            int length;
            if ((flags & 32) != 0)
            {
                length = Byte() * 50;
            }
            else
            {
                length = shapeOffset >= 0 ? shapes[shapeOffset + 2] * 50 * repeat : 0;
            }
            var distance = (flags & 1) != 0 ? lastDistance : Word() * 50;
            var x = (flags & 2) != 0 ? lastX : Word() * 10;
            var y = (flags & 2) != 0 ? lastY : Word() * 10;
            var endX = x;
            var endY = y;
            if (shapeOffset >= 0)
            {
                var shapeFlags = shapes[shapeOffset];
                var point = shapeOffset + 3;
                var xBytes = (shapeFlags >> 4) & 3;
                var yBytes = (shapeFlags >> 6) & 3;
                if (xBytes > 2 || yBytes > 2)
                {
                    throw Invalid("Unsupported P8 path delta width.");
                }

                Require(shapes, point, xBytes + yBytes);
                var dx = xBytes switch
                {
                    2 => S16(shapes, point),
                    1 => (sbyte)shapes[point],
                    _ => 0
                };
                point += xBytes;
                var dy = yBytes switch
                {
                    2 => S16(shapes, point),
                    1 => (sbyte)shapes[point],
                    _ => 0
                };
                endX += dx * 10 * repeat * ((flags & 4) != 0 ? -1 : 1);
                endY += dy * 10 * repeat;
            }

            if ((flags & 8) != 0)
            {
                endX += Delta() * 10;
            }

            if ((flags & 16) != 0)
            {
                endY += Delta() * 10;
            }

            int? angle = null;
            int? extra = null;
            if (shape == 2)
            {
                angle = (sbyte)Byte() * 5;
                extra = (short)Word() * 10;
            }

            result.Add(new P8PathSegment(start, position - start, shape, flags, repeat, distance, distance + length, x,
                y, endX, endY, angle, extra));
            lastDistance = distance + length;
            lastX = endX;
            lastY = endY;
        }

        return result;
    }

    private static int[] IntArray(byte[] data, int count)
    {
        if (data.Length != count * 4)
        {
            throw Invalid("P8 resource reference table has the wrong length.");
        }

        return Enumerable.Range(0, count).Select(index => I32(data, index * 4)).ToArray();
    }

    private static int I32(byte[] data, int offset)
    {
        Require(data, offset, 4);
        return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
    }

    private static int U16(byte[] data, int offset)
    {
        Require(data, offset, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
    }

    private static int S16(byte[] data, int offset)
    {
        Require(data, offset, 2);
        return BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(offset));
    }

    private static int At(byte[] data, int offset, int end = int.MaxValue)
    {
        Require(data, offset, 1, end);
        return data[offset];
    }

    private static int Rgb(byte[] data, int offset)
    {
        Require(data, offset, 3);
        return (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];
    }

    private static void Require(byte[] data, int offset, int length, int end = int.MaxValue)
    {
        var limit = Math.Min(data.Length, end);
        if (offset < 0 || length < 0 || offset > limit || length > limit - offset)
        {
            throw Invalid("P8 resource record is truncated or out of range.");
        }
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException(message);
    }
}
