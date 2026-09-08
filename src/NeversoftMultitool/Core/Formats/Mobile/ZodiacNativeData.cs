using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Static data in the verified Zodiac THPS4 ARMZ resource. No game code is executed.</summary>
public static class ZodiacNativeData
{
    public const string SupportedArmSha256 = "d5dfa574470175fb48d18cba5a0239ee919498694a1321536185512739f34dc7";
    private const int ParentTable = 0xA39D0;

    private static readonly string[] Names =
        ["cal_coll", "alcatraz", "kona", "shipyard", "zoo", "london", "zone", "skatshop", "cellblock"];

    /// <summary>Reads a Palm resource database, then accepts only the statically verified executable revision.</summary>
    public static Source Parse(ReadOnlySpan<byte> prc, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var (image, offset, size) = ReadArmResource(prc, token);
        if (Convert.ToHexStringLower(SHA256.HashData(image)) != SupportedArmSha256)
        {
            throw new NotSupportedException(
                "This Zodiac ARMZ revision has not been verified; native table offsets are version-specific");
        }

        var pools = new List<int>();
        for (var index = 0; index < Names.Length; index++)
        {
            var parent = ParentTable + index * 0x3C;
            if (Word(image, parent + 56) == 0)
            {
                continue;
            }

            var table = Pointer(image, parent + 56, 28);
            for (var field = 0; field < 24; field += 4)
            {
                pools.Add(Pointer(image, table + field, 4));
            }
        }

        var levels = Enumerable.Range(0, Names.Length)
            .Select(index => ReadLevel(image, index, ParentTable + index * 0x3C, pools, token)).ToArray();
        return new Source(image, offset, size, levels);
    }

    internal static (byte[] Image, int Offset, int Size) ReadArmResource(ReadOnlySpan<byte> prc,
        CancellationToken token = default)
    {
        if (prc.Length < 78 || !prc.Slice(60, 8).SequenceEqual("applTHSL"u8)
                            || (BinaryPrimitives.ReadUInt16BigEndian(prc.Slice(32, 2)) & 1) == 0)
        {
            throw new InvalidDataException("Expected the Zodiac THPS4 Palm resource database");
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(prc.Slice(76, 2));
        var directoryEnd = 78 + count * 10;
        if (count == 0 || count > 4096 || directoryEnd > prc.Length - 2)
        {
            throw new InvalidDataException("Invalid Palm resource directory length");
        }

        var found = -1;
        var starts = new int[count + 1];
        starts[count] = prc.Length;
        var keys = new HashSet<ulong>();
        for (var i = 0; i < count; i++)
        {
            var row = prc.Slice(78 + i * 10, 10);
            var key = ((ulong)BinaryPrimitives.ReadUInt32BigEndian(row) << 16)
                      | BinaryPrimitives.ReadUInt16BigEndian(row.Slice(4, 2));
            var value = BinaryPrimitives.ReadUInt32BigEndian(row.Slice(6, 4));
            if (!keys.Add(key) || value < directoryEnd + 2 || value >= prc.Length
                || (i > 0 && value <= starts[i - 1]))
            {
                throw new InvalidDataException("Invalid Palm resource order, bounds or duplicate id");
            }

            starts[i] = (int)value;
            if (row[..4].SequenceEqual("ARMZ"u8))
            {
                if (found >= 0 || BinaryPrimitives.ReadUInt16BigEndian(row.Slice(4, 2)) != 1)
                {
                    throw new InvalidDataException("Ambiguous Zodiac ARMZ resource");
                }

                found = i;
            }
        }

        if (found < 0)
        {
            throw new InvalidDataException("Palm database has no Zodiac ARMZ resource");
        }

        var offset = starts[found];
        var size = starts[found + 1] - offset;
        if (size < 18 || !prc.Slice(offset, 3).SequenceEqual(new byte[] { 0x1F, 0x8B, 8 }))
        {
            throw new InvalidDataException("Invalid ARMZ gzip resource");
        }

        using var input = new MemoryStream(prc.Slice(offset, size).ToArray(), false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = gzip.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (output.Length + read > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("ARMZ resource exceeds the supported decompressed size bound");
            }

            output.Write(buffer, 0, read);
        }

        return (output.ToArray(), offset, size);
    }

    internal static Level ReadLevel(byte[] image, int index, int parent,
        IReadOnlyList<int>? occlusionPoolStarts = null, CancellationToken token = default)
    {
        Range(image, parent, 60);
        var header = Pointer(image, parent + 52, 48);
        var width = Count(image, header, 1, 128);
        var height = Count(image, header + 4, 1, 128);
        var grid = Raw(image, "cell-grid", Pointer(image, header + 8, width * height * 2), width * height * 2);
        var recordCount = Highest(grid.Data, -1) + 1;
        var records = Raw(image, "cell-records", Pointer(image, header + 12, recordCount * 12), recordCount * 12);
        var surfaceCount = 0;
        for (var i = 0; i < recordCount; i++)
        {
            if (records.Data[i * 12 + 10] > 12)
            {
                throw new InvalidDataException("Unsupported collision cell shape");
            }

            surfaceCount = Math.Max(surfaceCount, U16(records.Data, i * 12 + 4) + 1);
        }

        var surfaces = Raw(image, "surface-objects", Pointer(image, header + 16, surfaceCount * 40), surfaceCount * 40);
        var nodePool = Pointer(image, header + 28, 8);
        var rails = new SortedDictionary<int, Rail>();
        var memberships = new int[width * height][];
        var maxNode = 0;
        for (var i = 0; i < memberships.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var record = U16(grid.Data, i * 2);
            var first = U16(records.Data, record * 12 + 8);
            var pointers = new List<int>();
            if (first != ushort.MaxValue)
            {
                var node = checked(nodePool + first * 8);
                var visited = new HashSet<int>();
                while (true)
                {
                    Range(image, node, 8);
                    if (node < nodePool || (node - nodePool) % 8 != 0 || (node - nodePool) / 8 > 65535
                        || !visited.Add(node) || visited.Count > 4096)
                    {
                        throw new InvalidDataException("Invalid, cyclic or oversized Zodiac rail-node chain");
                    }

                    maxNode = Math.Max(maxNode, (node - nodePool) / 8);
                    var pointer = Word(image, node);
                    if (pointer != 0)
                    {
                        var at = Pointer(image, node, 48);
                        if (!rails.ContainsKey(at))
                        {
                            rails.Add(at, ReadRail(image, at));
                        }

                        pointers.Add(at);
                    }

                    if (Word(image, node + 4) == 0)
                    {
                        break;
                    }

                    node = Pointer(image, node + 4, 8);
                }
            }

            memberships[i] = pointers.ToArray();
        }

        var nodes = Raw(image, "rail-nodes", nodePool, (maxNode + 1) * 8);
        var mask = Word(image, parent + 56) == 0 ? null : ReadOcclusion(image, parent, occlusionPoolStarts, token);
        return new Level(index, (uint)index < Names.Length ? Names[index] : $"level_{index}", parent, header, width,
            height,
            grid, records, surfaces, nodes, rails.Values.ToArray(), memberships, mask);
    }

    private static Rail ReadRail(byte[] image, int offset)
    {
        var first = Word(image, offset);
        var second = Word(image, offset + 4);
        var kind = (first, second) switch
        {
            (0x81449, 0x81691) => "line",
            (0x81769, 0x81BC1) => "arc",
            (0x8194D, 0x81ABD) => "ground-following",
            _ => throw new InvalidDataException("Unverified Zodiac rail handler pair")
        };

        Point PointAt(int at)
        {
            return new Point(unchecked((int)Word(image, at)), unchecked((int)Word(image, at + 4)),
                unchecked((int)Word(image, at + 8)));
        }

        return new Rail(offset, first, second, Word(image, offset + 8), PointAt(offset + 12), PointAt(offset + 24),
            PointAt(offset + 36), kind, image.AsSpan(offset, 48).ToArray());
    }

    private static Occlusion ReadOcclusion(byte[] image, int parent,
        IReadOnlyList<int>? poolStarts, CancellationToken token = default)
    {
        var table = Pointer(image, parent + 56, 28);
        var width = (U16(image, parent) * 8 + 32) / 64;
        var height = (U16(image, parent + 2) * 8 + 32) / 64;
        if (width < 1 || height < 1 || width > 128 || height > 128 || (long)width * height * 4096 > 32_000_000)
        {
            throw new InvalidDataException("Invalid Zodiac occlusion dimensions");
        }

        Block Read(string name, int field, bool compressed, int rawSize)
        {
            token.ThrowIfCancellationRequested();
            var offset = Pointer(image, table + field, 4);
            if (!compressed)
            {
                return Raw(image, name, offset, rawSize);
            }

            var size = image[offset + 1] | (image[offset + 2] << 8) | (image[offset + 3] << 16);
            if (size <= 0 || size > 4_000_000 ||
                !GbaBiosLz77.TryDecompress(image, offset, out var data, out var consumed))
            {
                throw new InvalidDataException("Invalid Zodiac occlusion LZ77 payload");
            }

            return new Block(name, offset, consumed, true, data);
        }

        var elements = Read("occlusion-elements", 16, true, 0);
        var map = Read("occlusion-map", 0, image[table + 24] != 0, width * height * 2);
        if (map.Data.Length != width * height * 2)
        {
            throw new InvalidDataException("Occlusion map does not match native dimensions");
        }

        var minimumObjects = 0;
        for (var i = 0; i < map.Data.Length; i += 2)
        {
            if (U16(map.Data, i) < 0x8000)
            {
                minimumObjects = Math.Max(minimumObjects, U16(map.Data, i) + 1);
            }
        }
        // A raw table has no byte length. Its final map value is a chain START,
        // not the final object; walk each native rec[5] terminator to size it.
        if (image[table + 25] == 0)
        {
            var offset = Pointer(image, table + 4, 12);
            var limit = image.Length;
            for (var field = 0; field < 24; field += 4)
            {
                var other = Pointer(image, table + field, 4);
                if (other > offset)
                {
                    limit = Math.Min(limit, other);
                }
            }

            foreach (var other in poolStarts ?? [])
            {
                if (other > offset)
                {
                    limit = Math.Min(limit, other);
                }
            }

            for (var i = 0; i < map.Data.Length; i += 2)
            {
                var first = U16(map.Data, i);
                if (first >= 0x8000)
                {
                    continue;
                }

                var last = (int)first;
                while (true)
                {
                    if (last >= 65536 || last - first >= 4096)
                    {
                        throw new InvalidDataException("Oversized raw occlusion object chain");
                    }

                    if (offset + (last + 1) * 12 > limit)
                    {
                        throw new InvalidDataException("Raw occlusion object chain enters another native pool");
                    }

                    Range(image, offset + last * 12, 12);
                    if (image[offset + last++ * 12 + 5] != 0)
                    {
                        break;
                    }
                }

                minimumObjects = Math.Max(minimumObjects, last);
            }
        }

        var objects = Read("occlusion-objects", 4, image[table + 25] != 0, minimumObjects * 12);
        if (objects.Data.Length < minimumObjects * 12 || objects.Data.Length % 12 != 0)
        {
            throw new InvalidDataException("Invalid occlusion object table");
        }

        var previous = -1;
        for (var i = 0; i < map.Data.Length; i += 2)
        {
            var value = U16(map.Data, i);
            if (value >= 0x8000)
            {
                continue;
            }

            if ((previous < 0 && value != 0) || value <= previous || value >= objects.Data.Length / 12)
            {
                throw new InvalidDataException("Occlusion object runs do not partition their table");
            }

            previous = value;
            var last = (int)value;
            while (true)
            {
                if (last >= objects.Data.Length / 12 || last - value >= 4096)
                {
                    throw new InvalidDataException("Unterminated occlusion object chain");
                }

                if (objects.Data[last++ * 12 + 5] != 0)
                {
                    break;
                }
            }
        }

        var gridCells = 0;
        for (var i = 0; i < objects.Data.Length / 12; i++)
        {
            var rec = objects.Data.AsSpan(i * 12, 12);
            var w = (rec[2] - rec[0]) / 32;
            var h = (rec[3] - rec[1]) / 32;
            var stride = rec[4];
            if (stride < w)
            {
                throw new InvalidDataException("Occlusion grid stride is smaller than its bounds");
            }

            if ((U16(rec, 8) & 1) != 0)
            {
                throw new InvalidDataException("Unaligned occlusion grid reference");
            }

            if (w > 0 && h > 0)
            {
                gridCells = Math.Max(gridCells, U16(rec, 8) / 2 + (h - 1) * stride + w);
            }
        }

        var grids = Read("occlusion-grids", 8, true, gridCells * 2);
        if (grids.Data.Length < gridCells * 2 || grids.Data.Length % 2 != 0)
        {
            throw new InvalidDataException("Occlusion objects leave the grid pool");
        }

        var metatiles = Read("occlusion-metatiles", 12, image[table + 26] != 0, (Highest(grids.Data, -1) + 1) * 8);
        if (metatiles.Data.Length % 8 != 0 || elements.Data.Length % 32 != 0
                                           || Highest(grids.Data, -1) >= metatiles.Data.Length / 8
                                           || Highest(metatiles.Data, -1) >= elements.Data.Length / 32)
        {
            throw new InvalidDataException("Occlusion metatile or element references leave their pools");
        }

        var depthBase = Pointer(image, table + 20, 6);
        var profiles = new SortedDictionary<int, DepthProfile>();
        var depthBytes = 0;
        for (var i = 0; i < objects.Data.Length / 12; i++)
        {
            var relative = U16(objects.Data, i * 12 + 10) & ~1;
            if (profiles.ContainsKey(relative))
            {
                continue;
            }

            var offset = depthBase + relative;
            Range(image, offset, 6);
            var count = unchecked((short)U16(image, offset));
            if (count < 1 || count > 1024)
            {
                throw new InvalidDataException("Invalid native occlusion depth-profile count");
            }
            // Count is points: one absolute pair followed by count-1 delta pairs.
            // All adjacent source profiles close exactly at 2 + count*4 bytes.
            var bytes = 2 + count * 4;
            Range(image, offset, bytes);
            var steps = new DepthStep[count - 1];
            for (var j = 0; j < steps.Length; j++)
            {
                steps[j] = new DepthStep(unchecked((short)U16(image, offset + 6 + j * 4)),
                    unchecked((short)U16(image, offset + 8 + j * 4)));
            }

            profiles.Add(relative, new DepthProfile(relative, offset, unchecked((short)U16(image, offset + 2)),
                unchecked((short)U16(image, offset + 4)), steps, image.AsSpan(offset, bytes).ToArray()));
            depthBytes = Math.Max(depthBytes, relative + bytes);
        }

        var depth = Raw(image, "occlusion-depth-profiles", depthBase, depthBytes);
        return new Occlusion(table, width * 64, height * 64, [map, objects, grids, metatiles, elements], depth,
            profiles.Values.ToArray());
    }

    /// <summary>Union of authored one-bit coverage in image coordinates, with transparent uncovered pixels.</summary>
    public static byte[] RenderOcclusion(Occlusion mask, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var map = mask.Blocks[0].Data;
        var objects = mask.Blocks[1].Data;
        var grids = mask.Blocks[2].Data;
        var metatiles = mask.Blocks[3].Data;
        var elements = mask.Blocks[4].Data;
        var rgba = new byte[checked(mask.Width * mask.Height * 4)];
        var starts = new List<(int Cell, int Object)>();
        for (var i = 0; i < map.Length / 2; i++)
        {
            if (U16(map, i * 2) < 0x8000)
            {
                starts.Add((i, U16(map, i * 2)));
            }
        }

        for (var run = 0; run < starts.Count; run++)
        {
            token.ThrowIfCancellationRequested();
            var (cell, first) = starts[run];
            var end = first;
            while (objects[end * 12 + 5] == 0)
            {
                end++;
            }

            end++;
            var originX = cell % (mask.Width / 64) * 64;
            var originY = cell / (mask.Width / 64) * 64;
            for (var i = first; i < end; i++)
            {
                var rec = objects.AsSpan(i * 12, 12);
                var w = (rec[2] - rec[0]) / 32;
                var h = (rec[3] - rec[1]) / 32;
                var stride = rec[4];
                var start = U16(rec, 8) / 2;
                for (var gy = 0; gy < h; gy++)
                {
                    for (var gx = 0; gx < w; gx++)
                {
                    var meta = U16(grids, (start + gy * stride + gx) * 2);
                    for (var q = 0; q < 4; q++)
                    {
                        var element = U16(metatiles, meta * 8 + q * 2);
                        if (element == 0)
                            {
                                continue;
                            }

                            var px = originX + rec[0] + gx * 32 + q % 2 * 16;
                        var py = originY + rec[1] + gy * 32 + q / 2 * 16;
                        for (var y = 0; y < 16; y++)
                        {
                            if (py + y >= mask.Height)
                                {
                                    continue;
                                }

                                var bits = U16(elements, element * 32 + y * 2);
                            for (var x = 0; x < 16 && px + x < mask.Width; x++)
                                {
                                    if ((bits & (1 << x)) != 0)
                                    {
                                        rgba.AsSpan(((py + y) * mask.Width + px + x) * 4, 4).Fill(255);
                                    }
                                }
                            }
                    }
                }
                }
            }
        }

        return rgba;
    }

    private static int Highest(ReadOnlySpan<byte> data, int ignore)
    {
        var highest = -1;
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var value = U16(data, i);
            if (value != ignore)
            {
                highest = Math.Max(highest, value);
            }
        }

        return highest;
    }

    private static Block Raw(byte[] image, string name, int offset, int length)
    {
        Range(image, offset, length);
        return new Block(name, offset, length, false, image.AsSpan(offset, length).ToArray());
    }

    private static int Count(byte[] data, int at, int minimum, int maximum)
    {
        var value = Word(data, at);
        if (value < minimum || value > maximum)
        {
            throw new InvalidDataException("Invalid native data count");
        }

        return (int)value;
    }

    private static int Pointer(byte[] data, int at, int bytes)
    {
        var value = Word(data, at);
        if (value > int.MaxValue || value % 4 != 0)
        {
            throw new InvalidDataException("Invalid native data pointer");
        }

        Range(data, (int)value, bytes);
        return (int)value;
    }

    private static uint Word(byte[] data, int at)
    {
        Range(data, at, 4);
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
    }

    private static ushort U16(ReadOnlySpan<byte> data, int at)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(at, 2));
    }

    private static void Range(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > data.Length - length)
        {
            throw new InvalidDataException("Native data range leaves ARMZ image");
        }
    }

    public sealed record Source(byte[] ArmImage, int ResourceOffset, int ResourceSize, IReadOnlyList<Level> Levels);

    public sealed record Block(string Name, int Offset, int StoredSize, bool Compressed, byte[] Data);

    public readonly record struct Point(int X, int Y, int Z);

    public sealed record Rail(
        int Offset,
        uint SnapHandler,
        uint TangentHandler,
        uint Flags,
        Point P0,
        Point P1,
        Point Centre,
        string Kind,
        byte[] Data);

    public readonly record struct DepthStep(short DeltaU, short DeltaV);

    public sealed record DepthProfile(
        int RelativeOffset,
        int Offset,
        short StartU,
        short StartV,
        IReadOnlyList<DepthStep> Steps,
        byte[] Data)
    {
        /// <summary>
        ///     Evaluates the signed native predicate while it addresses authored profile data.
        ///     Returns false beyond the final endpoint: native lookahead then reaches neighboring
        ///     records, whose caller-dependent behavior is not inferred here. U/V remain caller coordinates.
        /// </summary>
        public bool TryEvaluate(int u, int v, out bool passes)
        {
            passes = false;
            if (u < StartU)
            {
                return true;
            }

            var currentU = (int)StartU;
            var currentV = (int)StartV;
            foreach (var step in Steps)
            {
                var endU = unchecked(currentU + step.DeltaU);
                if (u < endU)
                {
                    passes = unchecked(step.DeltaV * (u - currentU)) <= unchecked(step.DeltaU * (v - currentV));
                    return true;
                }

                currentU = endU;
                currentV = unchecked(currentV + step.DeltaV);
            }

            return false;
        }
    }

    public sealed record Occlusion(
        int TableOffset,
        int Width,
        int Height,
        IReadOnlyList<Block> Blocks,
        Block? DepthTable = null,
        IReadOnlyList<DepthProfile>? DepthProfiles = null);

    public sealed record Level(
        int Index,
        string Name,
        int ParentOffset,
        int HeaderOffset,
        int Width,
        int Height,
        Block CellGrid,
        Block CellRecords,
        Block Surfaces,
        Block RailNodes,
        IReadOnlyList<Rail> Rails,
        IReadOnlyList<int[]> CellRails,
        Occlusion? Mask);
}
