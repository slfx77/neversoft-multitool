using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Original six-layer Proving Ground area records, images and global pickup bindings.</summary>
public sealed class PgSceneData
{
    private PgSceneData()
    {
    }

    public required PgSceneBindings Bindings { get; init; }
    public required IReadOnlyList<PgLayerScale> Scales { get; init; }
    public required IReadOnlyList<byte> Visibility { get; init; }
    public required IReadOnlyList<PgDefinitionGroup> Definitions { get; init; }
    public required IReadOnlyList<PgArea> Areas { get; init; }
    public required IReadOnlyList<PgBackdrop> Backdrops { get; init; }
    public required IReadOnlyList<PgImageBank> ImageBanks { get; init; }
    public required IReadOnlyList<PgCollectibleImage> Collectibles { get; init; }
    public required IReadOnlyList<PgSceneResource> Resources { get; init; }

    public static PgSceneData Parse(IReadOnlyDictionary<int, byte[]> resources, PgSceneBindings bindings,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(bindings);
        token.ThrowIfCancellationRequested();
        if (resources.Count is < 1 or > 256 || resources.Any(p =>
                                                p.Key is < 0 or > 255 || ResourceLength(p.Value) > 2 * 1024 * 1024)
                                            || resources.Sum(p => (long)p.Value.Length) > 16 * 1024 * 1024)
        {
            throw Invalid("Resource inventory exceeds supported byte or ID bounds.");
        }

        if (bindings.MatrixResource is < 0 or > 250 || bindings.Collectibles.Count != 9 ||
            bindings.Collectibles.Select(p => p.Slot).Distinct().Count() != 9 ||
            bindings.Collectibles.Any(p =>
                p.Slot is < 0 or > 8 || p.GlobalSlot is < 0 or > 255 || p.ResourceId is < 0 or > 255))
        {
            throw Invalid("Scene resource or collectible bindings are invalid.");
        }

        var retained = new SortedDictionary<int, byte[]>();

        byte[] Required(int id)
        {
            token.ThrowIfCancellationRequested();
            if (id is < 0 or > 255 || !resources.TryGetValue(id, out var source))
            {
                throw Invalid($"Scene resource {id} is absent.");
            }

            if (!retained.TryGetValue(id, out var data))
            {
                data = source.ToArray();
                retained.Add(id, data);
            }

            return data;
        }

        var root = bindings.MatrixResource;
        var matrix = Required(root);
        if (matrix.Length is not (9 * 24 or 12 * 24))
        {
            throw Invalid("Area matrix must contain nine or twelve rows of six resource IDs.");
        }

        var count = matrix.Length / 24;
        var selectors = Required(root + 1);
        var scales = Required(root + 2);
        var colors = Required(root + 3);
        var definitions = ReadDefinitions(Required(root + 4));
        var backgroundData = Required(root + 5);
        if (selectors.Length != count || scales.Length != 28 || colors.Length is < 6 or > 1536 ||
            colors.Length % 6 != 0 ||
            selectors.Any(selector => selector >= colors.Length / 6))
        {
            throw Invalid("Backdrop selector, colors or projection tables are inconsistent.");
        }

        var layerScales = Enumerable.Range(0, 7)
            .Select(i => new PgLayerScale(S16(scales, i * 4), S16(scales, i * 4 + 2))).ToArray();
        if (layerScales.Skip(1).Any(s => s.X <= 0 || s.Y <= 0))
        {
            throw Invalid("Layer projection has a nonpositive divisor.");
        }

        var visibility = Required(bindings.VisibilityResource);
        if (visibility.Length != 7 || visibility.Any(v => v > 1))
        {
            throw Invalid("Visibility must have seven binary source values.");
        }

        var areas = new List<PgArea>();
        var placementCount = 0;
        for (var area = 0; area < count; area++)
        {
            var layers = new List<PgAreaLayer>();
            for (var layer = 0; layer < 6; layer++)
            {
                var id = I32(matrix, area * 24 + layer * 4);
                var placements = id == -1 ? [] : ReadPlacements(Required(id), definitions[layer], token);
                if ((placementCount += placements.Count) > 32768)
                {
                    throw Invalid("Scene placement count exceeds 32,768 records.");
                }

                layers.Add(new PgAreaLayer(layer, id, placements));
            }

            areas.Add(new PgArea(area, selectors[area], layers));
        }

        var pixels = 0;

        PgSceneImage Decode(byte[] bytes, int start, int end, int id, int index)
        {
            token.ThrowIfCancellationRequested();
            if (start < 0 || end < start || end > bytes.Length)
            {
                throw Invalid("Image record leaves its source bank.");
            }

            if (start == end)
            {
                return new PgSceneImage(index, id, start, 0, 0, 0, 0, "", []);
            }

            if (end - start < 2 || U16(bytes, start) != end - start - 2)
            {
                throw Invalid("Image record length is inconsistent.");
            }

            if (end - start == 2)
            {
                return new PgSceneImage(index, id, start, 2, 0, 0, 0, "", []);
            }

            var decoded =
                InfospaceImageBank.DecodeImage(bytes.AsSpan(start + 2, end - start - 2), start, 16_777_216 - pixels);
            if (decoded.EncodedLength != end - start - 2)
            {
                throw Invalid("Image decoder did not consume its complete record.");
            }

            pixels = checked(pixels + decoded.Width * decoded.Height);
            return new PgSceneImage(index, id, start, end - start, decoded.EncodedLength, decoded.Width, decoded.Height,
                Hash(bytes.AsSpan(start + 2, decoded.EncodedLength)), decoded.Pixels);
        }

        var backdropImages = new List<PgSceneImage>();
        for (var cursor = 0; cursor < backgroundData.Length;)
        {
            Require(backgroundData, cursor, 2);
            var end = cursor + 2 + U16(backgroundData, cursor);
            backdropImages.Add(Decode(backgroundData, cursor, end, root + 5, backdropImages.Count));
            cursor = end;
            if (backdropImages.Count > 256)
            {
                throw Invalid("Backdrop count exceeds its selector range.");
            }
        }

        if (backdropImages.Count != 0 && backdropImages.Count != colors.Length / 6)
        {
            throw Invalid("Backdrop image and color counts differ.");
        }

        var backdrops = Enumerable.Range(0, colors.Length / 6).Select(i => new PgBackdrop(i,
            colors.AsSpan(i * 6, 3).ToArray(), colors.AsSpan(i * 6 + 3, 3).ToArray(),
            backdropImages.Count == 0 ? null : backdropImages[i])).ToArray();
        var bankIds = Required(bindings.ImageBanksResource);
        var offsetIds = Required(bindings.ImageOffsetsResource);
        if (bankIds.Length != 48 || offsetIds.Length != 48)
        {
            throw Invalid("Image routing must retain twelve paired slots.");
        }

        var banks = new List<PgImageBank>();
        for (var slot = 0; slot < 12; slot++)
        {
            var bankId = I32(bankIds, slot * 4);
            var offsetId = I32(offsetIds, slot * 4);
            if (bankId == -1 && offsetId == -1)
            {
                banks.Add(new PgImageBank(slot, -1, -1, []));
                continue;
            }

            var bank = Required(bankId);
            var offsets = Required(offsetId);
            var entries = definitions[slot % 6].Records.Count;
            if (offsets.Length != entries * 2 || (entries == 0 && bank.Length != 0) ||
                (entries != 0 && U16(offsets, 0) != 0))
            {
                throw Invalid("Image-offset count does not match its definition group.");
            }

            var images = new List<PgSceneImage>();
            for (var index = 0; index < entries; index++)
            {
                var start = U16(offsets, index * 2);
                var end = index + 1 < entries ? U16(offsets, index * 2 + 2) : bank.Length;
                images.Add(Decode(bank, start, end, bankId, index));
            }

            banks.Add(new PgImageBank(slot, bankId, offsetId, images));
        }

        var collectibles = new List<PgCollectibleImage>();
        foreach (var binding in bindings.Collectibles)
        {
            var data = Required(binding.ResourceId);
            if (data.Length < 24 || data[0] != 0x89 || !data.AsSpan(1, 7).SequenceEqual("PNG\r\n\u001a\n"u8))
            {
                throw Invalid("Collectible override must be an original PNG.");
            }

            var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16));
            var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
            if (width == 0 || height == 0 || (ulong)width * height > (ulong)(16_777_216 - pixels))
            {
                throw Invalid("Collectible pixels exceed the retained image budget.");
            }

            var parsed = StandardImageFile.Parse(data);
            if (!parsed.Success || parsed.Textures.Count != 1)
            {
                throw Invalid("Collectible PNG failed strict decoding.");
            }

            var png = parsed.Textures[0];
            pixels = checked(pixels + png.Width * png.Height);
            collectibles.Add(new PgCollectibleImage(binding.Slot, binding.GlobalSlot,
                new PgSceneImage(binding.Slot, binding.ResourceId, 0, data.Length, data.Length, png.Width, png.Height,
                    Hash(data), png.Pixels ?? throw Invalid("Collectible image has no decoded pixels."))));
        }

        return new PgSceneData
        {
            Bindings = bindings with { Collectibles = bindings.Collectibles.ToArray() },
            Scales = layerScales,
            Visibility = visibility.ToArray(),
            Definitions = definitions,
            Areas = areas,
            Backdrops = backdrops,
            ImageBanks = banks,
            Collectibles = collectibles,
            Resources = retained.Select(pair => new PgSceneResource(pair.Key, Hash(pair.Value), pair.Value)).ToArray()
        };
    }

    private static List<PgDefinitionGroup> ReadDefinitions(byte[] data)
    {
        Require(data, 0, 12);
        var starts = Enumerable.Range(0, 6).Select(i => U16(data, i * 2)).ToArray();
        if (starts[0] != 12 || starts.Zip(starts.Skip(1)).Any(p => p.First >= p.Second))
        {
            throw Invalid("Definition group offsets are not consecutive ordered groups.");
        }

        var result = new List<PgDefinitionGroup>();
        for (var layer = 0; layer < 6; layer++)
        {
            var start = starts[layer];
            var end = layer == 5 ? data.Length : starts[layer + 1];
            Require(data, start, 1);
            var count = data[start];
            if (count > 64 || end > data.Length || start + 1 + count * 2 > end)
            {
                throw Invalid("Definition table count exceeds its group or placement index range.");
            }

            var cursor = start + 1 + count * 2;
            var records = new List<PgDefinition>();
            for (var index = 0; index < count; index++)
            {
                var offset = U16(data, start + 1 + index * 2);
                if (offset == 0)
                {
                    records.Add(new PgDefinition(index, 0, data[0], true, [data[0]], [], 0, 0, []));
                    continue;
                }

                if (offset != cursor || cursor >= end)
                {
                    throw Invalid("Definition records overlap or leave unclaimed bytes.");
                }

                var flags = data[cursor];
                if (flags is not (0 or 1 or 5 or 8 or 16))
                {
                    throw Invalid("Unsupported definition flags.");
                }

                Require(data, cursor, flags == 8 ? 5 : 1);
                var size = flags switch { 0 or 16 => 1, 1 => 4, 5 => 6, _ => 5 + data[cursor + 4] * 4 };
                if (cursor + size > end)
                {
                    throw Invalid("Definition record exceeds its group.");
                }

                var points = flags == 8
                    ? Enumerable.Range(0, data[cursor + 4])
                        .Select(i => new PgPoint(S16(data, cursor + 5 + i * 4), S16(data, cursor + 7 + i * 4)))
                        .ToArray()
                    : [];
                if (flags == 8 && (points.Length is < 2 or > 127 ||
                                   data.AsSpan(cursor + 1, 3).ContainsAnyInRange((byte)128, byte.MaxValue)))
                {
                    throw Invalid("Point-chain count or signed Graphics color is unsupported.");
                }

                records.Add(new PgDefinition(index, offset, flags, false, data.AsSpan(cursor, size).ToArray(),
                    flags is 1 or 5 or 8 ? data.AsSpan(cursor + 1, 3).ToArray() : [],
                    flags == 5 ? data[cursor + 4] : 0, flags == 5 ? unchecked((sbyte)data[cursor + 5]) : 0, points));
                cursor += size;
            }

            if (cursor != end)
            {
                throw Invalid("Definition group has trailing bytes.");
            }

            result.Add(new PgDefinitionGroup(layer, start, end, records));
        }

        return result;
    }

    private static List<PgPlacement> ReadPlacements(byte[] data, PgDefinitionGroup group,
        CancellationToken token)
    {
        var result = new List<PgPlacement>();
        for (var cursor = 0; cursor < data.Length;)
        {
            token.ThrowIfCancellationRequested();
            Require(data, cursor, 7);
            var flags = data[cursor];
            var index = flags & 63;
            if (index >= group.Records.Count)
            {
                throw Invalid("Placement references an absent definition slot.");
            }

            var definition = group.Records[index];
            var size = 7 + (definition.Flags & 1) * (2 + ((flags & 128) >> 5));
            Require(data, cursor, size);
            if ((definition.Flags & 4) != 0 && index + 2 >= group.Records.Count)
            {
                throw Invalid("Three-cell placement references absent cap slots.");
            }

            var x = U24(data, cursor + 1);
            var y = U24(data, cursor + 4);
            int? ex = null, ey = null;
            if (size == 9)
            {
                ex = data[cursor + 7];
                ey = data[cursor + 8];
            }
            else if (size == 13)
            {
                ex = U24(data, cursor + 7);
                ey = U24(data, cursor + 10);
            }

            result.Add(new PgPlacement(result.Count, cursor, cursor + size, flags, index, definition.Offset,
                x, y, WorldCoordinate(x), WorldCoordinate(y), ex, ey, data.AsSpan(cursor, size).ToArray()));
            if (result.Count > 32768)
            {
                throw Invalid("Placement resource exceeds its record budget.");
            }

            cursor += size;
        }

        return result;
    }

    internal static int WorldCoordinate(int raw)
    {
        var value = unchecked(raw * 10);
        return (value & 0x800000) != 0 ? value | unchecked((int)0xff000000) : value;
    }

    private static int U24(byte[] data, int at)
    {
        return (data[at] << 16) | (data[at + 1] << 8) | data[at + 2];
    }

    private static int U16(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at, 2));
    }

    private static short S16(byte[] data, int at)
    {
        return BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(at, 2));
    }

    private static int I32(byte[] data, int at)
    {
        return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at, 4));
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    private static void Require(byte[] data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > data.Length - count)
        {
            throw Invalid("Scene record exceeds its resource bounds.");
        }
    }

    private static int ResourceLength(byte[]? bytes)
    {
        return bytes?.Length ?? throw Invalid("Resource inventory exceeds supported byte or ID bounds.");
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG scene: " + message);
    }
}
