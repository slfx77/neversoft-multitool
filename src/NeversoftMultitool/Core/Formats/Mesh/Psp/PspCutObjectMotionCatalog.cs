using System.Buffers.Binary;
using System.Collections.Frozen;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Exact physical Remix CUT ownership of a body's OBA actor-world track.
///     OBA member keys select the numeric camera segment; the OBA name table
///     selects the CIF ObjectName. Neither join uses skeletal bone ordinals.
/// </summary>
/// <remarks>
///     BOOT.BIN 0x91C60..0x91C78 compares OBA names with ObjectName and retains
///     the matching index. The ordinary body path at 0x90B90 uses that track.
///     InternalSkinnedHead has a separate parent/neck composition path: its
///     metadata identifies an exact supported parent, but its own OBA is never
///     authorized as direct placement. Returned keys retain authored global
///     timestamps and the shared parser's conjugated quaternion convention;
///     this helper does not rebase, compose, export, or apply scene placement.
/// </remarks>
internal static class PspCutObjectMotionCatalog
{
    private static readonly uint FieldObjects = QbChecksum.HashLower("Objects");
    private static readonly uint FieldObjectName = QbChecksum.HashLower("ObjectName");
    private static readonly uint FieldType = QbChecksum.HashLower("Type");
    private static readonly uint TypeInternalSkinnedModel = QbChecksum.HashLower("InternalSkinnedModel");
    private static readonly uint TypeInternalSkinnedHead = QbChecksum.HashLower("InternalSkinnedHead");

    internal static bool TryRead(ArchiveAssetBackend backend, out Map? map)
    {
        ArgumentNullException.ThrowIfNull(backend);
        map = null;
        try
        {
            if (!PspCutAnimationCatalog.TryRead(backend, out var catalog) || catalog == null)
            {
                return false;
            }

            var entries = backend.Entries.Where(static entry =>
                    entry.Name.EndsWith(".oba", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static entry => entry.Crc).ToArray();
            if (entries.Length != catalog.Segments.Count)
            {
                return false;
            }

            for (var index = 0; index < entries.Length; index++)
            {
                if (entries[index].Crc != (uint)index)
                {
                    return false;
                }
            }

            if (!TryReadOwners(backend, catalog, out var owners))
            {
                return false;
            }

            map = new Map(catalog, entries, owners);
            return true;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }
    }

    internal static bool TryReadSegment(Map map, int index, out Segment? segment)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.TryReadSegment(index, out segment);
    }

    internal static bool TryReadObjectTrack(
        ArchiveAssetBackend backend,
        PspCutAnimationCatalog.Segment segment,
        uint objectKey,
        out SkaBoneTrack? track)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(segment);
        track = null;
        return TryRead(backend, out var map) && map != null
                                             && TryReadObjectTrack(map, segment, objectKey, out track);
    }

    internal static bool TryReadObjectTrack(Map map,
        PspCutAnimationCatalog.Segment segment, uint objectKey, out SkaBoneTrack? track)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(segment);
        track = null;
        if ((uint)segment.Index >= (uint)map.AnimationCatalog.Segments.Count
            || map.AnimationCatalog.Segments[segment.Index] != segment
            || !map.Owners.TryGetValue(objectKey, out var owner) || owner.Kind != ObjectKind.Body
            || !map.TryReadSegment(segment.Index, out var objectSegment) || objectSegment == null)
        {
            return false;
        }

        return objectSegment.Tracks.TryGetValue(objectKey, out track);
    }

    private static bool TryReadOwners(ArchiveAssetBackend backend, PspCutAnimationCatalog.Map catalog,
        out FrozenDictionary<uint, ObjectOwner> owners)
    {
        owners = FrozenDictionary<uint, ObjectOwner>.Empty;
        var entries = backend.Entries.Where(static entry =>
            entry.Name.EndsWith(".cif2", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (entries.Length != 1)
        {
            return false;
        }

        var fields = QbStructBuffer.Parse(ReadExact(backend, entries[0]));
        if (!TryField(fields, FieldObjects, out var objectField)
            || objectField.Value is not QbStructBuffer.Array objects)
        {
            return false;
        }

        var types = new Dictionary<uint, uint>();
        foreach (var element in objects.Elements)
        {
            if (element is not List<QbStructBuffer.Component> declaration
                || !TryField(declaration, FieldObjectName, out var name)
                || !name.IsNameValue || name.Value is not uint key || key == 0)
            {
                return false;
            }

            var kind = TryField(declaration, FieldType, out var type)
                       && type is { IsNameValue: true, Value: uint value }
                ? value
                : 0;
            if (!types.TryAdd(key, kind))
            {
                return false;
            }
        }

        var result = new Dictionary<uint, ObjectOwner>();
        foreach (var binding in catalog.SkinRigs.Bindings)
        {
            var type = types.GetValueOrDefault(binding.SkinNameChecksum);
            // The runtime's ObjectName - 1 parent link is not restricted to
            // head types. A nominal body with any declared parent follows the
            // separate neck-parent path too; do not invent direct OBA motion
            // or allow an unsupported head -> body -> ancestor chain.
            if (type == TypeInternalSkinnedModel
                && types.ContainsKey(unchecked(binding.SkinNameChecksum - 1)))
            {
                continue;
            }

            if (type == TypeInternalSkinnedModel || type == TypeInternalSkinnedHead)
            {
                result.Add(binding.SkinNameChecksum, new ObjectOwner(binding.SkinNameChecksum,
                    type == TypeInternalSkinnedHead ? ObjectKind.Head : ObjectKind.Body, null, binding));
            }
        }

        foreach (var owner in result.Values.ToArray())
        {
            // Runtime 0x91A30..0x91A50 resolves a head's exact ObjectName - 1.
            // Authorize only an independently local-owned body, never another
            // head, an external model, or a same-count compatible skeleton.
            var parentKey = unchecked(owner.ObjectKey - 1);
            if (owner.IsHead && result.TryGetValue(parentKey, out var parent) && !parent.IsHead)
            {
                result[owner.ObjectKey] = owner with { ParentBodyObjectKey = parentKey };
            }
        }

        owners = result.ToFrozenDictionary();
        return true;
    }

    private static byte[] ReadExact(ArchiveAssetBackend backend, ArchiveEntry entry)
    {
        var data = backend.ReadEntryBytes(entry);
        if (data.LongLength != entry.Size)
        {
            throw new InvalidDataException("Truncated PSP CUT object-motion member.");
        }

        return data;
    }

    private static bool IsReadFailure(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or OverflowException
            or ObjectDisposedException or NotSupportedException;
    }

    private static bool TryField(IReadOnlyList<QbStructBuffer.Component> fields, uint name,
        out QbStructBuffer.Component component)
    {
        var matches = fields.Where(field => field.NameChecksum == name).Take(2).ToArray();
        component = matches.Length == 1 ? matches[0] : null!;
        return matches.Length == 1;
    }

    internal enum ObjectKind
    {
        Body,
        Head
    }

    internal sealed record ObjectOwner(
        uint ObjectKey,
        ObjectKind Kind,
        uint? ParentBodyObjectKey,
        PspCutSkinRigResolver.Binding SkinRig)
    {
        internal bool IsHead => Kind == ObjectKind.Head;
    }

    /// <summary>
    ///     One physical ownership snapshot. Reuse it for an import operation;
    ///     selected OBA payloads are parsed at most once, including failures.
    ///     No process-wide cache can leak tracks between CUTs or open handles.
    /// </summary>
    internal sealed class Map
    {
        private readonly ArchiveEntry[] _entries;
        private readonly Dictionary<int, Segment?> _segments = [];
        private readonly Lock _sync = new();

        private static bool HasExactObjectLayout(ReadOnlySpan<byte> data)
        {
            if (data.Length < 28 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 1)
            {
                return false;
            }

            var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            // The 689 shipped Remix OBAs use these four profiles. Bit 22 widens
            // per-object key counts; bit 8 does not change the 16-byte float keys.
            if (flags is not (0x17111000u or 0x17111100u or 0x17511000u or 0x17511100u))
            {
                return false;
            }

            var duration = BinaryPrimitives.ReadSingleLittleEndian(data[8..]);
            var count = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            var qCount = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
            var tCount = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
            if (!float.IsFinite(duration) || duration < 0 || count == 0
                || BinaryPrimitives.ReadUInt32LittleEndian(data[24..]) != 0)
            {
                return false;
            }

            // Bound the parser's arrays before allocation and accept only the
            // canonical aligned layout. The broader legacy parser also supports a
            // different two-byte-biased platform format, not this OBA profile.
            var countTableEnd = 28L + count * ((flags & SkaFile.FlagHiResFramePointers) != 0 ? 8L : 6L);
            var streamStart = (countTableEnd + 3) & ~3L;
            var expectedEnd = streamStart + ((long)qCount + tCount) * 16;
            if (expectedEnd != data.Length || streamStart > data.Length)
            {
                return false;
            }

            for (var offset = (int)countTableEnd; offset < streamStart; offset++)
            {
                if (data[offset] != 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasValidKeys(SkaBoneTrack track, PspCutAnimationCatalog.Segment segment, float duration)
        {
            // Every paired shipped OBA track starts at its camera window's start.
            // BOOT 0x90DFC..0x90F80 advances CAM and OBA together using only CAM's
            // duration. OBA sampling at 0x90824..0x90848 passes the shared clock.
            // 0x15F88 brackets actual timestamps and holds each final key. Thus, OBA
            // duration need not equal or cover CAM's window. Validate keys against
            // their own header, preserving early holds AND later keys needed to
            // interpolate at CAM's endpoint. Neither stream is rescaled or trimmed.
            if (track.RotationKeys.Length == 0 || track.TranslationKeys.Length == 0
                                               || !SameEndpoint(track.RotationKeys[0].Time, segment.StartTime)
                                               || !SameEndpoint(track.TranslationKeys[0].Time, segment.StartTime))
            {
                return false;
            }

            var previous = -1f;
            foreach (var key in track.RotationKeys)
            {
                var length = key.Rotation.LengthSquared();
                if (!ValidTime(key.Time, previous, duration) || !float.IsFinite(length) || length <= 0)
                {
                    return false;
                }

                previous = key.Time;
            }

            previous = -1f;
            foreach (var key in track.TranslationKeys)
            {
                if (!ValidTime(key.Time, previous, duration)
                    || !float.IsFinite(key.Translation.X) || !float.IsFinite(key.Translation.Y)
                    || !float.IsFinite(key.Translation.Z))
                {
                    return false;
                }

                previous = key.Time;
            }

            return true;
        }

        private static bool ValidTime(float time, float previous, float duration)
        {
            return float.IsFinite(time) && time >= 0 && time > previous
                   && (time <= duration || SameEndpoint(time, duration));
        }

        private static bool SameEndpoint(float left, float right)
        {
            return float.IsFinite(left) && float.IsFinite(right)
                                        && Math.Abs(left - right) <=
                                        Math.Max(Math.Abs(MathF.BitIncrement(right) - right) * 2, 1e-6f);
        }

        private static Segment? ReadSegment(ArchiveAssetBackend backend, ArchiveEntry entry,
            PspCutAnimationCatalog.Segment window)
        {
            try
            {
                var data = ReadExact(backend, entry);
                if (!HasExactObjectLayout(data))
                {
                    return null;
                }

                var animation = SkaFile.ParseLegacyExact(data);
                if (animation.CustomKeys.Length != 0)
                {
                    return null;
                }

                var tracks = new Dictionary<uint, SkaBoneTrack>();
                foreach (var candidate in animation.BoneTracks)
                {
                    if (candidate.BoneNameChecksum is not { } name || name == 0 || !tracks.TryAdd(name, candidate)
                        || !HasValidKeys(candidate, window, animation.Duration))
                    {
                        return null;
                    }
                }

                return new Segment(window, tracks.ToFrozenDictionary());
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                return null;
            }
        }

        internal Map(PspCutAnimationCatalog.Map animationCatalog, ArchiveEntry[] entries,
            FrozenDictionary<uint, ObjectOwner> owners)
        {
            AnimationCatalog = animationCatalog;
            // ArchiveEntry is mutable. Lazy reads retain the authenticated
            // physical ranges rather than allowing later UI metadata changes
            // to retarget an already-created ownership map.
            _entries = entries.Select(static entry => new ArchiveEntry
            {
                Name = entry.Name,
                Directory = entry.Directory,
                Crc = entry.Crc,
                Offset = entry.Offset,
                Size = entry.Size
            }).ToArray();
            Owners = owners;
        }

        internal PspCutAnimationCatalog.Map AnimationCatalog { get; }
        internal ArchiveAssetBackend SourceBackend => AnimationCatalog.SkinRigs.SourceBackend;
        internal IReadOnlyDictionary<uint, ObjectOwner> Owners { get; }

        internal bool TryReadSegment(int index, out Segment? segment)
        {
            segment = null;
            if ((uint)index >= (uint)_entries.Length)
            {
                return false;
            }

            lock (_sync)
            {
                if (!_segments.TryGetValue(index, out segment))
                {
                    segment = ReadSegment(SourceBackend, _entries[index], AnimationCatalog.Segments[index]);
                    _segments.Add(index, segment);
                }

                return segment != null;
            }
        }
    }

    internal sealed record Segment(
        PspCutAnimationCatalog.Segment Window,
        IReadOnlyDictionary<uint, SkaBoneTrack> Tracks);
}
