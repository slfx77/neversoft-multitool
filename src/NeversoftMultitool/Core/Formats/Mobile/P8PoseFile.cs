using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Original P8 packed joint codes, clip records and authored path timing/motion.</summary>
public sealed class P8PoseFile
{
    private const int MaximumResourceBytes = 262144;
    private const int MaximumRetainedBytes = 2 * 1024 * 1024;
    private const int MaximumPoses = 1024;
    private const int MaximumKeys = 8192;
    private const int MaximumPathRecords = 8192;
    private static readonly int[] Deltas = [-8, -7, -4, -3, -2, 0, 1, 2, 3, 4];
    public P8PoseData Data { get; }
    public P8PoseProfile? Profile { get; }

    private P8PoseFile(P8PoseData data, P8PoseProfile? profile) { Data = data; Profile = profile; }

    public static P8PoseFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar?.Type != ArchiveAssetType.Jar) throw Invalid("Input must be an original P8 JAR");
        var canvases = jar.Entries.Where(entry => entry.FullName == "a.class").ToArray();
        if (canvases.Length != 1 || canvases[0].Size > 2 * 1024 * 1024)
            throw Invalid("Canvas is absent, duplicated or too large");
        var profile = P8PoseSourceProfile.Find(Hash(jar.ReadEntry(canvases[0])));
        var resources = new Dictionary<int, byte[]>();
        var routes = new Dictionary<int, (string Archive, long Offset)>();
        var ids = new HashSet<int>();
        long archiveBytes = 0, retainedBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Name.StartsWith("res", StringComparison.Ordinal) || !entry.Name.EndsWith(".raw", StringComparison.Ordinal) ||
                entry.Name.Length < 7 || entry.Name.AsSpan(3, entry.Name.Length - 7).ContainsAnyExceptInRange('0', '9')) continue;
            if (entry.Size > 16 * 1024 * 1024 || (archiveBytes += entry.Size) > 16 * 1024 * 1024)
                throw Invalid("Resource archives exceed the byte budget");
            using var archive = jar.TryOpenNested(entry);
            if (archive?.Type != ArchiveAssetType.J2meResource) throw Invalid("Malformed resource archive");
            foreach (var resource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (resource.Name.Length < 12 || !int.TryParse(resource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 || !ids.Add(id)) throw Invalid("Resource IDs are invalid or duplicated");
                if (!Deltas.Contains(id - profile.ResourceBase)) continue;
                if (resource.Size > MaximumResourceBytes || (retainedBytes += resource.Size) > MaximumRetainedBytes)
                    throw Invalid("Retained resources exceed the byte budget");
                resources.Add(id, archive.ReadEntry(resource));
                routes.Add(id, (entry.FullName, resource.Offset));
            }
        }
        var parsed = Parse(resources, profile.ResourceBase, profile.AngleBitWidth, profile.FrameBytes, token);
        var provenance = parsed.Data.Resources.Select(resource => resource with
        {
            Archive = routes[resource.Id].Archive,
            ArchiveOffset = routes[resource.Id].Offset
        }).ToArray();
        return new(parsed.Data with { Resources = provenance }, profile);
    }

    public static P8PoseFile Parse(IReadOnlyDictionary<int, byte[]> resources, int resourceBase,
        int angleBitWidth, int frameBytes, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(resources); token.ThrowIfCancellationRequested();
        if (resourceBase is < 8 or > 251 || angleBitWidth is not (5 or 6 or 8) || frameBytes is < 1 or > 64 || resources.Count > 256)
            throw Invalid("Unsupported resource base or packed-frame profile");
        long inputBytes = 0;
        foreach (var pair in resources)
        {
            token.ThrowIfCancellationRequested();
            if (pair.Key is < 0 or > 255 || pair.Value == null || (inputBytes += pair.Value.Length) > 16 * 1024 * 1024)
                throw Invalid("Input resource dictionary exceeds its bounds");
        }
        var provenance = new List<P8PoseResource>();
        var retained = 0;
        foreach (var delta in Deltas)
        {
            token.ThrowIfCancellationRequested();
            var id = resourceBase + delta;
            if (!resources.TryGetValue(id, out var bytes)) throw Invalid($"Required resource {id} is missing");
            if (bytes.Length > MaximumResourceBytes || (retained += bytes.Length) > MaximumRetainedBytes)
                throw Invalid("Retained resources exceed the byte budget");
            var kind = delta switch { -8 => "hierarchy", -7 => "lengths", -4 => "poses", -3 => "clip_offsets", -2 => "clips", _ => $"level_{delta:D2}" };
            provenance.Add(new(id, kind, null, null, bytes.Length, Hash(bytes), $"resources/resource_{id:D3}_{kind}.bin", bytes));
        }
        byte[] Required(int delta) => resources[resourceBase + delta];
        var hierarchy = new Cursor(Required(-8));
        var lengths = new Cursor(Required(-7));
        var definitions = new List<P8PoseJoint>();
        var angleBits = 0; var radialBits = 0;
        for (var joint = 0; joint < 25; joint++)
        {
            token.ThrowIfCancellationRequested();
            var parent = hierarchy.SignedByte(); var mirror = hierarchy.SignedByte();
            if (joint == 0 ? parent != -1 || mirror != -1 : parent < 0 || parent >= joint || mirror < -1 || mirror >= joint)
                throw Invalid("Joint hierarchy has an invalid parent or mirror");
            var lengthOffset = lengths.Position;
            var maximum = parent == -1 ? lengths.Word() : lengths.Byte();
            var bits = 0;
            if (mirror == -1)
            {
                for (var value = maximum; value > 1; value >>= 1) bits++;
                if (bits == 0) throw Invalid("Explicit joint has a zero radial bit width");
            }
            definitions.Add(new(joint, joint * 2, parent, mirror, lengthOffset, maximum,
                mirror == -1 ? angleBits : null, mirror == -1 ? angleBitWidth : 0,
                mirror == -1 ? radialBits : null, bits));
            if (mirror != -1) continue;
            angleBits += angleBitWidth; radialBits += bits;
        }
        hierarchy.End(); lengths.End();
        if (definitions.Count(joint => joint.Mirror == -1) != 23) throw Invalid("Source profile requires 23 explicit and two mirrored joints");
        var angleBytes = (angleBits + 7) / 8; var radialBytes = (radialBits + 7) / 8;
        if (angleBytes + radialBytes != frameBytes) throw Invalid("Joint fields do not match the verified frame stride");
        definitions = definitions.Select(joint => joint.RadialBitOffset == null ? joint :
            joint with { RadialBitOffset = joint.RadialBitOffset + angleBytes * 8 }).ToList();
        var encodedPoses = Required(-4);
        if (encodedPoses.Length == 0 || encodedPoses.Length % frameBytes != 0 || encodedPoses.Length / frameBytes > MaximumPoses)
            throw Invalid("Packed pose count or frame boundary is invalid");
        var poses = new List<P8PackedPose>();
        for (var index = 0; index < encodedPoses.Length / frameBytes; index++)
        {
            token.ThrowIfCancellationRequested();
            var offset = index * frameBytes;
            var bytes = encodedPoses.AsSpan(offset, frameBytes);
            var joints = new List<P8PoseJointCodes>();
            foreach (var joint in definitions)
            {
                token.ThrowIfCancellationRequested();
                if (joint.Mirror != -1) { joints.Add(new(joint.Index, null, null, null, null)); continue; }
                var angle = Bits(bytes, joint.AngleBitOffset!.Value, joint.AngleBitWidth);
                var radial = Bits(bytes, joint.RadialBitOffset!.Value, joint.RadialBitWidth);
                joints.Add(new(joint.Index, angle, ((angle << (8 - angleBitWidth)) * 360) >> 8,
                    radial, (radial << 8) / ((1 << joint.RadialBitWidth) - 1)));
            }
            var anglePadding = angleBytes * 8 - angleBits; var radialPadding = radialBytes * 8 - radialBits;
            poses.Add(new(index, offset, frameBytes, Hash(bytes), anglePadding, Bits(bytes, angleBits, anglePadding),
                radialPadding, Bits(bytes, angleBytes * 8 + radialBits, radialPadding), joints));
        }

        var offsetBytes = Required(-3);
        if (offsetBytes.Length is < 2 or > 506 || (offsetBytes.Length & 1) != 0) throw Invalid("Clip reference table is malformed");
        var references = new List<P8PoseClipReference>();
        for (var offset = 0; offset < offsetBytes.Length; offset += 2)
            references.Add(new(offset / 2 + 3, offset, BinaryPrimitives.ReadUInt16BigEndian(offsetBytes.AsSpan(offset))));
        var encodedClips = Required(-2); var clips = new List<P8PoseClip>();
        var end = 0; var keyCount = 0;
        foreach (var offset in references.Select(reference => reference.ClipOffset).Distinct().Order())
        {
            token.ThrowIfCancellationRequested();
            if (offset != end) throw Invalid("Clip records contain an unexplained gap or overlap");
            var cursor = new Cursor(encodedClips, offset);
            var flags = cursor.Byte(); var count = cursor.Byte(); var duration = cursor.Byte(); var mode = flags & 15;
            var xBytes = (flags >> 4) & 3; var yBytes = (flags >> 6) & 3;
            if (mode > 2 || count == 0 || mode != 0 && count < 2 || duration == 0 || xBytes > 2 || yBytes > 2)
                throw Invalid("Clip flags, key count, duration or displacement width is invalid");
            if ((keyCount += count) > MaximumKeys) throw Invalid("Clip keys exceed the aggregate budget");
            var x = cursor.Signed(xBytes); var y = cursor.Signed(yBytes);
            var header = cursor.Position - offset;
            var keys = new List<P8PoseKey>();
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var keyOffset = cursor.Position; var pose = cursor.Word(); var phase = cursor.Word();
                if (pose >= poses.Count) throw Invalid("Clip references a missing pose");
                var rawSelectors = mode == 0 || index != count - 1 ? cursor.Take(12) : ReadOnlySpan<byte>.Empty;
                var selectors = new List<P8PoseSelector>();
                if (!rawSelectors.IsEmpty)
                {
                    var selectorIndex = 0;
                    foreach (var joint in definitions.Where(joint => joint.Mirror == -1))
                    {
                        var value = rawSelectors[selectorIndex >> 1] >> ((1 - (selectorIndex & 1)) * 4) & 15;
                        selectors.Add(new(joint.Index, value, value & 7, (value & 8) != 0)); selectorIndex++;
                    }
                }
                keys.Add(new(index, keyOffset, pose, phase, Convert.ToHexStringLower(rawSelectors), selectors));
            }
            end = cursor.Position;
            clips.Add(new(offset, end - offset, Hash(encodedClips.AsSpan(offset, end - offset)), flags, mode, count,
                duration, duration * 50, xBytes, yBytes, x, y, header,
                Convert.ToHexStringLower(encodedClips.AsSpan(offset + 3, header - 3)),
                keys.Zip(keys.Skip(1)).Any(pair => pair.First.Phase >= pair.Second.Phase), mode == 1, keys));
        }
        if (end != encodedClips.Length) throw Invalid("Clip stream has unexplained trailing bytes");
        var byOffset = clips.ToDictionary(clip => clip.Offset);
        var clipIds = references.ToDictionary(reference => reference.Id, reference => byOffset[reference.ClipOffset]);
        var levels = new List<P8PoseLevel>(); var pathRecords = 0;
        for (var level = 0; level < 5; level++)
        {
            token.ThrowIfCancellationRequested();
            levels.Add(ReadLevel(Required(level), level, resourceBase + level, clipIds, ref pathRecords, token));
        }
        return new(new(resourceBase, angleBitWidth, frameBytes, provenance, definitions, poses, references, clips, levels), null);
    }

    private static P8PoseLevel ReadLevel(byte[] bytes, int level, int resourceId,
        IReadOnlyDictionary<int, P8PoseClip> clips, ref int records, CancellationToken token)
    {
        var header = new Cursor(bytes);
        var duration = header.Word() * 50; var count = header.Byte(); var environment = header.Byte();
        if (count is < 1 or > 32) throw Invalid("Level strip count is invalid");
        var boundaries = new List<int[]>();
        for (var strip = 0; strip < count; strip++) boundaries.Add([header.Word(), header.Word(), header.Word(), header.Word()]);
        var lastEnd = header.Position; var strips = new List<P8PosePathStrip>();
        for (var strip = 0; strip < count; strip++)
        {
            token.ThrowIfCancellationRequested();
            var bounds = boundaries[strip];
            if (bounds[0] != lastEnd || bounds.Zip(bounds.Skip(1)).Any(pair => pair.First > pair.Second) || bounds[3] > bytes.Length)
                throw Invalid("Level section offsets are inconsistent");
            var cursor = new Cursor(bytes, bounds[0], bounds[1]);
            var segments = new List<P8PosePathSegment>();
            var previousEnd = 0; var previousX = 0; var previousY = 0;
            while (!cursor.AtEnd)
            {
                token.ThrowIfCancellationRequested(); Budget(ref records);
                var offset = cursor.Position; var kind = cursor.Byte(); var flags = cursor.Byte(); var repetitions = (flags >> 6) + 1;
                P8PoseClip? clip = null;
                if (kind >= 3 && !clips.TryGetValue(kind, out clip)) throw Invalid("Path references a missing clip");
                int? overrideDuration = (flags & 32) != 0 ? cursor.Byte() : null;
                int? overrideStart = (flags & 1) == 0 ? cursor.Word() : null;
                int? overrideX = (flags & 2) == 0 ? cursor.Word() : null;
                int? overrideY = (flags & 2) == 0 ? cursor.Word() : null;
                var segmentDuration = overrideDuration * 50 ?? (clip?.DefaultDurationMilliseconds ?? 0) * repetitions;
                var start = overrideStart * 50 ?? previousEnd;
                var x = overrideX * 10 ?? previousX; var y = overrideY * 10 ?? previousY;
                var mirror = (flags & 4) != 0;
                int? extraX = (flags & 8) != 0 ? cursor.Delta() : null;
                int? extraY = (flags & 16) != 0 ? cursor.Delta() : null;
                var endX = checked(x + (clip?.DisplacementXUnits10 ?? 0) * 10 * repetitions * (mirror ? -1 : 1) + (extraX ?? 0) * 10);
                var endY = checked(y + (clip?.DisplacementYUnits10 ?? 0) * 10 * repetitions + (extraY ?? 0) * 10);
                int? angle = kind == 2 ? cursor.SignedByte() * 5 : null;
                int? extraOffset = kind == 2 ? (short)cursor.Word() * 10 : null;
                var endTime = checked(start + segmentDuration);
                segments.Add(new(offset, cursor.Position - offset, kind, clip?.Offset, flags, repetitions, mirror,
                    overrideDuration, overrideStart, overrideX, overrideY, extraX, extraY, segmentDuration,
                    start, endTime, x, y, endX, endY, angle, extraOffset,
                    Convert.ToHexStringLower(bytes.AsSpan(offset, cursor.Position - offset))));
                previousEnd = endTime; previousX = endX; previousY = endY;
            }
            cursor = new Cursor(bytes, bounds[1], bounds[2]);
            var intervals = new List<P8PosePathInterval>();
            while (!cursor.AtEnd)
            {
                token.ThrowIfCancellationRequested(); Budget(ref records);
                var offset = cursor.Position; var flags = cursor.Byte(); var start = cursor.Word() * 50; var length = cursor.Word() * 50;
                intervals.Add(new(offset, flags, start, length, Convert.ToHexStringLower(bytes.AsSpan(offset, 5))));
            }
            cursor = new Cursor(bytes, bounds[2], bounds[3]);
            var events = new List<P8PosePathEvent>();
            while (!cursor.AtEnd)
            {
                token.ThrowIfCancellationRequested(); Budget(ref records);
                var offset = cursor.Position; var kind = cursor.Byte(); var start = cursor.Word() * 50; var length = cursor.Byte() * 50;
                var payloadLength = kind switch { 0 or 1 or 4 => 1 + cursor.Peek(), 2 or 3 => 1, 5 => 2, _ => 0 };
                var payload = cursor.Take(payloadLength);
                events.Add(new(offset, kind, start, length, Convert.ToHexStringLower(payload),
                    Convert.ToHexStringLower(bytes.AsSpan(offset, cursor.Position - offset))));
            }
            strips.Add(new(strip, bounds, segments, intervals, events)); lastEnd = bounds[3];
        }
        if (lastEnd != bytes.Length) throw Invalid("Level has unexplained trailing bytes");
        return new(level, resourceId, duration, environment, strips);
    }

    private static void Budget(ref int count) { if (++count > MaximumPathRecords) throw Invalid("Path records exceed the aggregate budget"); }
    private static int Bits(ReadOnlySpan<byte> bytes, int offset, int count)
    {
        if (offset < 0 || count < 0 || count > 16 || offset + count > bytes.Length * 8) throw Invalid("Packed joint field exceeds its frame");
        var value = 0;
        for (var bit = 0; bit < count; bit++) value = value * 2 + ((bytes[(offset + bit) >> 3] >> (7 - ((offset + bit) & 7))) & 1);
        return value;
    }
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static InvalidDataException Invalid(string message) => new("P8 poses: " + message + ".");
    private sealed class Cursor(byte[] bytes, int position = 0, int? end = null)
    {
        public int Position { get; private set; } = position;
        private int Limit => end ?? bytes.Length;
        public bool AtEnd => Position == Limit;
        public int Peek() { if (Position < 0 || Position >= Limit || Limit > bytes.Length) throw Invalid("Truncated resource field"); return bytes[Position]; }
        public int Byte() => Take(1)[0];
        public int SignedByte() => (sbyte)Byte();
        public int Word() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        public int Signed(int width) => width switch { 0 => 0, 1 => SignedByte(), 2 => (short)Word(), _ => throw Invalid("Unknown signed field width") };
        public int Delta() { var first = SignedByte(); if ((first & 1) == 0) return first >> 1;
            var value = ((first & 254) << 7) | Byte(); return (value & 16384) != 0 ? value - 32768 : value; }
        public ReadOnlySpan<byte> Take(int count)
        {
            if (Position < 0 || Limit > bytes.Length || Position > Limit || count < 0 || count > Limit - Position) throw Invalid("Truncated resource field");
            var value = bytes.AsSpan(Position, count); Position += count; return value;
        }
        public void End() { if (!AtEnd) throw Invalid("Trailing resource bytes"); }
    }
}

public sealed record P8PoseData(int ResourceBase, int AngleBitWidth, int FrameBytes, IReadOnlyList<P8PoseResource> Resources,
    IReadOnlyList<P8PoseJoint> JointDefinitions, IReadOnlyList<P8PackedPose> Poses, IReadOnlyList<P8PoseClipReference> ClipReferences,
    IReadOnlyList<P8PoseClip> Clips, IReadOnlyList<P8PoseLevel> Levels);
public sealed record P8PoseResource(int Id, string Kind, string? Archive, long? ArchiveOffset, int EncodedLength, string Sha256,
    string FileName, [property: JsonIgnore] byte[] Bytes);
public sealed record P8PoseJoint(int Index, int HierarchyOffset, int Parent, int Mirror, int LengthOffset, int MaximumLength,
    int? AngleBitOffset, int AngleBitWidth, int? RadialBitOffset, int RadialBitWidth);
public sealed record P8PoseJointCodes(int Joint, int? AngleCode, int? AngleDegrees, int? RadialCode, int? RadialNormalized256);
public sealed record P8PackedPose(int Index, int Offset, int EncodedLength, string Sha256, int AnglePaddingBits, int AnglePaddingCode,
    int RadialPaddingBits, int RadialPaddingCode, IReadOnlyList<P8PoseJointCodes> Joints);
public sealed record P8PoseClipReference(int Id, int TableOffset, int ClipOffset);
public sealed record P8PoseSelector(int Joint, int Raw, int InterpolationMode, bool LongAngleWrap);
public sealed record P8PoseKey(int Index, int Offset, int Pose, int Phase, string SelectorsHex, IReadOnlyList<P8PoseSelector> Selectors);
public sealed record P8PoseClip(int Offset, int EncodedLength, string Sha256, int Flags, int Mode, int KeyCount,
    int DurationUnits50Ms, int DefaultDurationMilliseconds, int DisplacementXBytes, int DisplacementYBytes,
    int DisplacementXUnits10, int DisplacementYUnits10, int HeaderBytes, string HeaderHex,
    bool NonmonotonicPhases, bool UnverifiedPhaseMode, IReadOnlyList<P8PoseKey> Keys);
public sealed record P8PosePathSegment(int Offset, int ByteLength, int Kind, int? ClipOffset, int Flags, int Repetitions,
    bool MirrorX, int? DurationOverrideUnits50Ms, int? StartOverrideUnits50Ms, int? PositionOverrideXUnits10,
    int? PositionOverrideYUnits10, int? ExtraDisplacementXUnits10, int? ExtraDisplacementYUnits10,
    int DurationMilliseconds, int StartMilliseconds, int EndMilliseconds, int StartX, int StartY, int EndX, int EndY,
    int? ExtraAngle, int? ExtraOffset, string RawHex);
public sealed record P8PosePathInterval(int Offset, int Flags, int StartMilliseconds, int DurationMilliseconds, string RawHex);
public sealed record P8PosePathEvent(int Offset, int Kind, int StartMilliseconds, int DurationMilliseconds, string PayloadHex, string RawHex);
public sealed record P8PosePathStrip(int Index, IReadOnlyList<int> SectionOffsets, IReadOnlyList<P8PosePathSegment> Segments,
    IReadOnlyList<P8PosePathInterval> Intervals, IReadOnlyList<P8PosePathEvent> Events);
public sealed record P8PoseLevel(int Index, int ResourceId, int DurationMilliseconds, int Environment, IReadOnlyList<P8PosePathStrip> Strips);
