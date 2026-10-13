using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-bound PG rider atlases, joint codes, clips and authored component orders.</summary>
public sealed class PgBodyFile
{
    private const int MaximumPixels = 16_777_216;

    private PgBodyFile(PgBodyData data, PgBodySourceProfile? profile)
    {
        Data = data;
        Profile = profile;
    }

    public PgBodyData Data { get; }
    public PgBodySourceProfile? Profile { get; }

    public static PgBodyFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > 16 * 1024 * 1024)
        {
            throw Invalid("Original JAR exceeds the byte budget.");
        }

        var snapshot = new byte[(int)input.Length];
        for (var cursor = 0; cursor < snapshot.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(snapshot.AsSpan(cursor, Math.Min(65536, snapshot.Length - cursor)));
            if (count == 0)
            {
                throw Invalid("Original JAR ended during the bounded read.");
            }

            cursor += count;
        }

        token.ThrowIfCancellationRequested();
        if (input.ReadByte() != -1)
        {
            throw Invalid("Original JAR changed length during the bounded read.");
        }

        using var jar = JarArchiveFileSystem.Open(snapshot, path, path, 0, null);
        if (jar.Entries.Count > 4096)
        {
            throw Invalid("Original JAR exceeds the entry budget.");
        }

        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        long classBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.EndsWith(".class", StringComparison.Ordinal))
            {
                continue;
            }

            if (classes.Count >= 64 || entry.Size > 2 * 1024 * 1024 || (classBytes += entry.Size) > 8 * 1024 * 1024)
            {
                throw Invalid("Class inventory exceeds its count or byte budget.");
            }

            if (!classes.TryAdd(entry.FullName, Hash(jar.ReadEntry(entry))))
            {
                throw Invalid("Class entry is duplicated.");
            }
        }

        var profile = PgBodySourceProfiles.Find(PgSceneSourceProfiles.Find(classes));
        var resources = new Dictionary<int, byte[]>();
        var sources = new Dictionary<int, (string Archive, long Offset)>();
        var ids = new HashSet<int>();
        long archiveBytes = 0, retainedBytes = 0;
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
                throw Invalid("Resource archives exceed the byte budget.");
            }

            using var archive = jar.TryOpenNested(entry, token);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                throw Invalid("Malformed resource archive.");
            }

            foreach (var resource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (resource.Name.Length < 12 || !int.TryParse(resource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 || !ids.Add(id))
                {
                    throw Invalid("Resource IDs are invalid or duplicated.");
                }

                if (id < profile.ResourceBase || id > profile.ResourceBase + 8)
                {
                    continue;
                }

                if (resource.Size > 2 * 1024 * 1024 || (retainedBytes += resource.Size) > 16 * 1024 * 1024)
                {
                    throw Invalid("Retained resources exceed the byte budget.");
                }

                resources.Add(id, archive.ReadEntry(resource));
                sources.Add(id, (entry.FullName, resource.Offset));
            }
        }

        var file = Parse(resources, profile.ResourceBase, profile.AngleBits, profile.FrameBytes, token);
        return new PgBodyFile(file.Data with
        {
            Package = Hash(snapshot),
            Resources = file.Data.Resources.Select(resource => resource with
            {
                Archive = sources[resource.ResourceId].Archive,
                ArchiveOffset = sources[resource.ResourceId].Offset
            }).ToArray()
        }, profile);
    }

    public static PgBodyFile Parse(IReadOnlyDictionary<int, byte[]> resources, int resourceBase,
        int angleBits, int frameBytes, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        token.ThrowIfCancellationRequested();
        if (resourceBase is < 0 or > 247 || resources.Count > 256 ||
            (angleBits, frameBytes) is not ((5, 28) or (6, 31) or (8, 36)))
        {
            throw Invalid("Unsupported resource or packed-frame profile.");
        }

        long bytes = 0;
        foreach (var pair in resources)
        {
            token.ThrowIfCancellationRequested();
            if (pair.Key is < 0 or > 255 || ResourceLength(pair.Value) > 2 * 1024 * 1024 ||
                (bytes += pair.Value.Length) > 16 * 1024 * 1024)
            {
                throw Invalid("Input resources exceed their byte budget.");
            }
        }

        byte[] Required(int delta)
        {
            return resources.TryGetValue(resourceBase + delta, out var raw)
                ? raw
                : throw Invalid($"Required resource {resourceBase + delta} is missing.");
        }

        var provenance = Enumerable.Range(0, 9).Select(delta => new PgBodyResource(resourceBase + delta, null, null,
            Required(delta).Length, Hash(Required(delta)), Required(delta))).ToArray();
        var hierarchy = new Cursor(Required(0));
        var lengths = new Cursor(Required(1));
        var joints = new List<PgBodyJoint>();
        var radialBits = 0;
        var explicitCount = 0;
        var roots = 0;
        for (var index = 0; index < 25; index++)
        {
            token.ThrowIfCancellationRequested();
            var parent = hierarchy.SignedByte();
            var mirror = hierarchy.SignedByte();
            if (parent < -1 || parent >= index || mirror < -1 || mirror >= index || (parent == -1 && mirror != -1))
            {
                throw Invalid("Joint parent or mirrored-joint reference is invalid.");
            }

            var maximum = parent == -1 ? lengths.Word() : lengths.Byte();
            if (parent == -1)
            {
                roots++;
            }

            var count = 0;
            if (mirror == -1)
            {
                for (var value = maximum; value > 1; value >>= 1)
                {
                    count++;
                }
            }

            if (mirror == -1 && count == 0)
            {
                throw Invalid("Explicit joint has no radial bits.");
            }

            joints.Add(new PgBodyJoint(index, parent, mirror, maximum, mirror == -1 ? explicitCount++ : null,
                mirror == -1 ? radialBits : null, count));
            radialBits += count;
        }

        hierarchy.End();
        lengths.End();
        var angleBytes = (explicitCount * angleBits + 7) / 8;
        if (roots != 2 || explicitCount != 23 || radialBits != 102 || angleBytes + (radialBits + 7) / 8 != frameBytes)
        {
            throw Invalid("Joint fields differ from the verified PG frame layout.");
        }

        var rawPoses = Required(4);
        if (rawPoses.Length == 0 || rawPoses.Length % frameBytes != 0 || rawPoses.Length / frameBytes > 1024)
        {
            throw Invalid("Pose count or frame boundary exceeds the supported bounds.");
        }

        var poses = new List<PgBodyPose>();
        for (var offset = 0; offset < rawPoses.Length; offset += frameBytes)
        {
            token.ThrowIfCancellationRequested();
            var raw = rawPoses.AsSpan(offset, frameBytes);
            var codes = new List<PgBodyJointCode>();
            foreach (var joint in joints.Where(joint => joint.Mirror == -1))
            {
                codes.Add(new PgBodyJointCode(joint.Index, Bits(raw, joint.ExplicitIndex!.Value * angleBits, angleBits),
                    Bits(raw, angleBytes * 8 + joint.RadialOffset!.Value, joint.RadialBits)));
            }

            poses.Add(new PgBodyPose(offset / frameBytes, offset, Hash(raw), codes));
        }

        var offsetsCursor = new Cursor(Required(5));
        if (offsetsCursor.Length is < 2 or > 512 || (offsetsCursor.Length & 1) != 0)
        {
            throw Invalid("Clip offset table is malformed.");
        }

        var offsets = new List<int>();
        while (offsetsCursor.Position < offsetsCursor.Length)
        {
            offsets.Add(offsetsCursor.Word());
        }

        var clips = new List<PgBodyClip>();
        var end = 0;
        var keyCount = 0;
        var rawClips = Required(6);
        foreach (var offset in offsets.Distinct().Order())
        {
            token.ThrowIfCancellationRequested();
            if (offset != end)
            {
                throw Invalid("Clip records contain a gap or overlap.");
            }

            var cursor = new Cursor(rawClips, offset);
            var flags = cursor.Byte();
            var count = cursor.Byte();
            var duration = cursor.SignedByte();
            var coefficient = BinaryPrimitives.ReadInt16LittleEndian(cursor.Take(2));
            var mode = flags & 15;
            if (mode > 2 || count == 0 || (mode != 0 && count < 2) || (keyCount += count) > 8192)
            {
                throw Invalid("Clip mode, count or total key budget is invalid.");
            }

            var keys = new List<PgBodyKey>();
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var keyOffset = cursor.Position;
                var pose = cursor.Word();
                var phase = cursor.Word();
                if (pose >= poses.Count)
                {
                    throw Invalid("Clip references a missing pose.");
                }

                var selectors = mode == 0 || index != count - 1 ? cursor.Take(12) : ReadOnlySpan<byte>.Empty;
                keys.Add(new PgBodyKey(index, keyOffset, pose, phase, Convert.ToHexStringLower(selectors)));
            }

            end = cursor.Position;
            clips.Add(new PgBodyClip(offset, end - offset, Hash(rawClips.AsSpan(offset, end - offset)), flags, mode,
                duration, coefficient,
                keys, keys.Zip(keys.Skip(1)).Any(pair => pair.Second.Phase < pair.First.Phase)));
        }

        if (end != rawClips.Length)
        {
            throw Invalid("Clip resource has unexplained trailing bytes.");
        }

        var (components, groups, atlases) = ReadAtlases(Required(2), Required(3), Required(7), token);
        var orderCursor = new Cursor(Required(8));
        var orderCount = orderCursor.SignedByte();
        var componentCount = orderCursor.SignedByte();
        if (orderCount is < 1 or > 64 || componentCount != 18)
        {
            throw Invalid("Component order dimensions are invalid.");
        }

        var orders = new List<PgBodyOrder>();
        var orderIds = new HashSet<int>();
        for (var i = 0; i < orderCount; i++)
        {
            token.ThrowIfCancellationRequested();
            var index = orderCursor.SignedByte();
            if (index < 0 || index >= orderCount || !orderIds.Add(index))
            {
                throw Invalid("Component order ID is invalid or duplicated.");
            }

            var values = Enumerable.Range(0, componentCount).Select(_ => orderCursor.Byte()).ToArray();
            if (values.Any(value => value >= 18))
            {
                throw Invalid("Component order references a missing component.");
            }

            orders.Add(new PgBodyOrder(index, values));
        }

        var transitionCount = orderCursor.SignedByte();
        if (transitionCount != offsets.Count)
        {
            throw Invalid("Component transition table does not cover every clip ID.");
        }

        var transitions = new List<PgBodyOrderTransitions>();
        var transitionRecords = 0;
        for (var clip = 0; clip < transitionCount; clip++)
        {
            token.ThrowIfCancellationRequested();
            var count = orderCursor.SignedByte();
            if (count < 0 || (transitionRecords += count) > 8192)
            {
                throw Invalid("Component transitions exceed their record budget.");
            }

            var records = new List<int[]>();
            for (var i = 0; i < count; i++)
            {
                var key = orderCursor.SignedByte();
                var order = orderCursor.SignedByte();
                if (key < 0 || order < 0 || order >= orderCount)
                {
                    throw Invalid("Component transition references are invalid.");
                }

                records.Add([key, order]);
            }

            transitions.Add(new PgBodyOrderTransitions(clip, records));
        }

        orderCursor.End();
        return new PgBodyFile(new PgBodyData("", resourceBase, provenance, joints, angleBits, frameBytes, radialBits,
            poses, offsets, clips,
            components, groups, atlases, orders, transitions), null);
    }

    private static (IReadOnlyList<PgBodyComponent> Components, IReadOnlyList<PgBodyGroup> Groups,
        IReadOnlyList<PgBodyAtlas> Atlases)
        ReadAtlases(byte[] lookup, byte[] metrics, byte[] encodedAtlases, CancellationToken token)
    {
        var lookupCursor = new Cursor(lookup);
        var directory = Enumerable.Range(0, 24).Select(_ => lookupCursor.Word()).ToArray();
        var components = new List<PgBodyComponent>();
        for (var index = 0; index < 18; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = lookupCursor.Position;
            var part = lookupCursor.SignedByte();
            var flags = lookupCursor.Byte();
            if (part is < 0 or >= 12 || flags > 3)
            {
                throw Invalid("Component part or flags are invalid.");
            }

            var pairs = new List<int[]>();
            for (var i = 0; i < 1 + ((flags & 1) != 0 ? 1 : 0) + ((flags & 2) != 0 ? 1 : 0); i++)
            {
                var first = lookupCursor.Byte();
                var second = lookupCursor.Byte();
                if (first >= 25 || second >= 25)
                {
                    throw Invalid("Component references a missing joint.");
                }

                pairs.Add([first, second]);
            }

            components.Add(new PgBodyComponent(index, offset, part, flags, pairs));
        }

        lookupCursor.End();
        var cursor = new Cursor(encodedAtlases);
        var groups = new List<PgBodyGroup>();
        var atlases = new List<PgBodyAtlas>();
        var pixels = 0;
        for (var part = 0; part < 12; part++)
        {
            token.ThrowIfCancellationRequested();
            var metric = new Cursor(metrics, directory[part * 2]);
            var count = metric.SignedByte();
            if (count is < 0 or > 64 || atlases.Count + count > 768)
            {
                throw Invalid("Sprite variants exceed their record budget.");
            }

            groups.Add(new PgBodyGroup(part, directory[part * 2], directory[part * 2 + 1], count));
            for (var variant = 0; variant < count; variant++)
            {
                token.ThrowIfCancellationRequested();
                var metricOffset = metric.Position;
                var rotations = metric.SignedByte();
                var cellCount = metric.SignedByte();
                var length = metric.Word();
                var bend = metric.SignedByte();
                var extent = metric.Byte();
                var mirror = metric.SignedByte();
                if (rotations < 0 || cellCount is < 0 or > 31)
                {
                    throw Invalid("Sprite rotation or physical cell count is invalid.");
                }

                var recordOffset = cursor.Position;
                var rectangles = new List<int[]>();
                for (var index = 0; index < cellCount; index++)
                {
                    var left = cursor.Byte();
                    var top = cursor.Byte();
                    var right = cursor.Byte();
                    var bottom = cursor.Byte();
                    if (right < left || bottom < top)
                    {
                        throw Invalid("Sprite crop is inverted.");
                    }

                    rectangles.Add([left, top, right, bottom]);
                }

                var encodedLength = cursor.Word();
                var imageOffset = cursor.Position;
                var raw = cursor.Take(encodedLength);
                var cells = new List<PgBodyCell>();
                var width = 0;
                var height = 0;
                var colors = 0;
                var cellWidth = 0;
                var mode = "absent";
                var transparent = false;
                byte[] rgba = [];
                if (encodedLength != 0)
                {
                    if (cellCount == 0)
                    {
                        throw Invalid("Encoded atlas has no physical cells.");
                    }

                    var decoded = InfospaceImageBank.DecodeImage(raw, imageOffset, MaximumPixels - pixels);
                    width = decoded.Width;
                    height = decoded.Height;
                    rgba = decoded.Pixels;
                    pixels += width * height;
                    cellWidth = width / cellCount;
                    colors = raw[4] + 1;
                    var bits = colors switch
                    {
                        <= 2 => 1,
                        <= 4 => 2,
                        <= 16 => 4,
                        _ => 8
                    };
                    if (colors == 2)
                    {
                        mode = "two-color-nibble-runs";
                    }
                    else
                    {
                        mode = raw[5 + colors * 3] == 0 ? $"indexed-rle-{bits}" : $"packed-lsb-{bits}";
                    }
                    transparent = raw[5] == 255 && raw[6] == 0 && raw[7] == 255;
                    if (cellWidth == 0)
                    {
                        throw Invalid("Atlas is narrower than its physical cell count.");
                    }

                    for (var index = 0; index < cellCount; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        var rectangle = rectangles[index];
                        if (rectangle[2] >= cellWidth || rectangle[3] >= height)
                        {
                            throw Invalid("Sprite crop lies outside its logical cell.");
                        }

                        var w = rectangle[2] + 1 - rectangle[0];
                        var h = rectangle[3] + 1 - rectangle[1];
                        if (w * h > MaximumPixels - pixels)
                        {
                            throw Invalid("Atlas and crop pixels exceed the retained budget.");
                        }

                        pixels += w * h;
                        var crop = new byte[w * h * 4];
                        for (var y = 0; y < h; y++)
                        {
                            token.ThrowIfCancellationRequested();
                            rgba.AsSpan(((rectangle[1] + y) * width + index * cellWidth + rectangle[0]) * 4, w * 4)
                                .CopyTo(crop.AsSpan(y * w * 4));
                        }

                        cells.Add(new PgBodyCell(index, w, h, Hash(crop), crop));
                    }
                }

                atlases.Add(new PgBodyAtlas(part, variant, metricOffset, rotations, cellCount, length, bend, extent,
                    mirror,
                    recordOffset, imageOffset, encodedLength, rectangles, cells, width, height, colors, mode,
                    transparent, Hash(rgba), cellWidth, rgba));
            }
        }

        cursor.End();
        return (components, groups, atlases);
    }

    private static int Bits(ReadOnlySpan<byte> bytes, int start, int count)
    {
        var value = 0;
        for (var i = 0; i < count; i++)
        {
            value = (value << 1) | ((bytes[(start + i) >> 3] >> (7 - ((start + i) & 7))) & 1);
        }

        return value;
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static int ResourceLength(byte[]? bytes)
    {
        return bytes?.Length ?? throw Invalid("Input resources exceed their byte budget.");
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG body: " + message);
    }

    private sealed class Cursor(byte[] raw, int position = 0)
    {
        public int Position { get; private set; } = position;
        public int Length => raw.Length;

        public int Byte()
        {
            return Take(1)[0];
        }

        public int SignedByte()
        {
            return (sbyte)Byte();
        }

        public int Word()
        {
            return BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        }

        public ReadOnlySpan<byte> Take(int count)
        {
            if (Position < 0 || Position > raw.Length || count < 0 || count > raw.Length - Position)
            {
                throw Invalid("Truncated body resource.");
            }

            var value = raw.AsSpan(Position, count);
            Position += count;
            return value;
        }

        public void End()
        {
            if (Position != raw.Length)
            {
                throw Invalid("Trailing body resource bytes.");
            }
        }
    }
}
