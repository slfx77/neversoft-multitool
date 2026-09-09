using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Physical Remix CUT animation ownership. CIF2 ObjectName selects the
///     first SKA; segment n selects unchecked(ObjectName + 10*n). The numeric
///     CAM member keys, not filenames or compatible bone counts, define n.
///     Missing object slots are legitimate and do not terminate later discovery.
/// </summary>
/// <remarks>
///     BOOT.BIN create_objects 0x910BC, transition 0x90E14, CAM loader 0x91F74,
///     and SKA registration 0x91E9C independently establish these joins. Each
///     segment is exported over its own authored global-time key window, rebased
///     to zero. This is not cinematic stitching, streaming, or object placement.
/// </remarks>
internal static class PspCutAnimationCatalog
{
    private static readonly uint FieldVersion = QbChecksum.HashLower("Version");
    private static readonly uint FieldObjects = QbChecksum.HashLower("Objects");
    private static readonly uint FieldObjectName = QbChecksum.HashLower("ObjectName");
    private static readonly uint FieldNumObjects = QbChecksum.HashLower("numObjects");
    private static readonly uint FieldDuration = QbChecksum.HashLower("camanimduration");

    internal static bool TryRead(ArchiveAssetBackend backend, out Map? map)
    {
        ArgumentNullException.ThrowIfNull(backend);
        map = null;
        try
        {
            if (!PspCutSkinRigResolver.TryRead(backend, out var skinRigs)
                || skinRigs == null || skinRigs.Bindings.Count == 0)
            {
                return false;
            }

            var cifEntries = backend.Entries.Where(static entry =>
                entry.Name.EndsWith(".cif2", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (cifEntries.Length != 1
                || backend.Entries.Any(static entry =>
                    entry.Name.EndsWith(".cif", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var cif = QbStructBuffer.Parse(ReadExact(backend, cifEntries[0]));
            if (!TryField(cif, FieldVersion, out var version) || version.Value is not (2 or 3)
                                                              || !TryField(cif, FieldObjects, out var objectsField)
                                                              || objectsField.Value is not QbStructBuffer.Array objects
                                                              || !TryField(cif, FieldNumObjects, out var countField)
                                                              || countField.Value is not int count ||
                                                              count != objects.Elements.Count
                                                              || !TryField(cif, FieldDuration, out var durationField)
                                                              || durationField.Value is not float duration ||
                                                              !float.IsFinite(duration) || duration < 0)
            {
                return false;
            }

            // Include external/non-skinned declarations in the collision guard:
            // an unsupported object must not donate its clip to a supported one.
            var objectKeys = new HashSet<uint>();
            foreach (var element in objects.Elements)
            {
                if (element is not List<QbStructBuffer.Component> fields
                    || !TryField(fields, FieldObjectName, out var field)
                    || !field.IsNameValue || field.Value is not uint key
                    || key == 0 || !objectKeys.Add(key))
                {
                    return false;
                }
            }

            var cameraEntries = backend.Entries.Where(static entry =>
                    entry.Name.EndsWith(".cam", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static entry => entry.Crc).ToArray();
            if (cameraEntries.Length == 0)
            {
                return false;
            }

            var segments = new List<Segment>(cameraEntries.Length);
            for (var index = 0; index < cameraEntries.Length; index++)
            {
                // The runtime starts at zero and increments the numeric CAM
                // key once per transition; count alone cannot prove this domain.
                var entry = cameraEntries[index];
                if (entry.Crc != (uint)index)
                {
                    return false;
                }

                var data = ReadExact(backend, entry);
                if (data.Length < 28 || BitConverter.ToUInt32(data, 0) != 1)
                {
                    return false;
                }

                var camera = SkaFile.ParseLegacyExact(data);
                if (!camera.IsCameraData || !camera.IsPlatformFormat
                                         || camera.BoneTracks.Length != 1 || !float.IsFinite(camera.Duration)
                                         || camera.Duration < 0)
                {
                    return false;
                }

                var track = camera.BoneTracks[0];
                if (track.RotationKeys.Length == 0 || track.TranslationKeys.Length == 0)
                {
                    return false;
                }

                ValidateTimes(track.RotationKeys.Select(static key => key.Time));
                ValidateTimes(track.TranslationKeys.Select(static key => key.Time));
                var start = Math.Min(track.RotationKeys[0].Time, track.TranslationKeys[0].Time);
                var end = Math.Max(track.RotationKeys[^1].Time, track.TranslationKeys[^1].Time);
                if (start < 0 || end < start || !SameEndpoint(end, camera.Duration)
                    || (end > duration && !SameEndpoint(end, duration))
                    || (index > 0 && start <= segments[^1].EndTime))
                {
                    return false;
                }

                segments.Add(new Segment(index, start, end));
            }

            if (!SameEndpoint(segments[^1].EndTime, duration))
            {
                return false;
            }

            var skas = backend.Entries.Where(static entry =>
                    entry.Name.EndsWith(".ska", StringComparison.OrdinalIgnoreCase))
                .GroupBy(static entry => entry.Crc)
                .ToDictionary(static group => group.Key, static group => group.ToArray());
            var claims = new Dictionary<uint, int>();
            foreach (var key in skas.Keys)
            {
                foreach (var segment in segments)
                {
                    // Bound the cross-product by physical TOC entries, not by a
                    // possibly much larger number of unreferenced CIF objects.
                    var objectKey = unchecked(key - 10u * (uint)segment.Index);
                    if (objectKeys.Contains(objectKey))
                    {
                        claims[key] = claims.GetValueOrDefault(key) + 1;
                    }
                }
            }

            var clips = new List<Clip>();
            foreach (var owner in skinRigs.Bindings)
            {
                foreach (var segment in segments)
                {
                    var key = AnimationKey(owner.SkinNameChecksum, segment.Index);
                    if (skas.TryGetValue(key, out var entries) && entries.Length == 1
                                                               && claims[key] == 1)
                    {
                        clips.Add(new Clip(owner, segment, entries[0]));
                    }
                }
            }

            map = new Map(skinRigs, segments.AsReadOnly(), clips.AsReadOnly());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException or OverflowException
                                       or ObjectDisposedException or NotSupportedException)
        {
            return false;
        }
    }

    internal static IReadOnlyList<AnimationProbe> FindForCharacter(
        ArchiveAssetSource source, int? boneCount, CancellationToken cancellationToken)
    {
        if (!PspCutObjectMotionCatalog.TryRead(source.Backend, out var motion) || motion == null)
        {
            return [];
        }

        var map = motion.AnimationCatalog;
        var results = new List<AnimationProbe>();
        foreach (var clip in map.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!MatchesSkin(source, clip.Owner)
                || !PspCutAnimationImport.TryGetPlacement(motion, clip, out _, out _))
            {
                continue;
            }

            var clipSource = new ArchiveAssetSource(source.Backend, clip.Entry);
            var probe = SkaFile.TryProbe(clipSource.ReadBytes());
            if (probe == null)
            {
                continue;
            }

            results.Add(new AnimationProbe(clipSource,
                $"Segment {clip.Segment.Index:D2} ({clip.Entry.Name})",
                clip.Segment.EndTime - clip.Segment.StartTime,
                probe.BoneCount,
                boneCount.HasValue && probe.BoneCount == boneCount)
            {
                PspCutSegmentIndex = clip.Segment.Index
            });
        }

        return results;
    }

    internal static bool MatchesSkin(ArchiveAssetSource source, PspCutSkinRigResolver.Binding owner)
    {
        return source.Backend.Entries.Any(entry => ReferenceEquals(entry, source.Entry))
               && source.Entry.Crc == owner.SkinNameChecksum
               && source.Entry.Offset == owner.SkinOffset && source.Entry.Size == owner.SkinSize
               && string.Equals(source.Entry.Name, owner.SkinEntryName, StringComparison.OrdinalIgnoreCase);
    }

    internal static SkaAnimation Decode(Map map, Clip clip, int boneCount)
    {
        return Rebase(DecodeGlobal(map, clip, boneCount), clip.Segment);
    }

    // Placement must sample the original global keys: rebasing/normalizing the
    // endpoints first changes NLERP between quantized, slightly non-unit keys.
    internal static SkaAnimation DecodeGlobal(Map map, Clip clip, int boneCount)
    {
        if (!map.Clips.Any(candidate => ReferenceEquals(candidate, clip)))
        {
            throw new InvalidDataException("PSP clip does not belong to the selected CUT catalog.");
        }

        var backend = map.SkinRigs.SourceBackend;
        var source = new ArchiveAssetSource(backend, clip.Entry);
        var data = source.ReadBytes();
        if (data.Length < 28 || BitConverter.ToUInt32(data, 0) != 1
                             || BitConverter.ToUInt32(data, 4) is not (0x06919000u or 0x06919100u))
        {
            throw new InvalidDataException("Unsupported Remix CUT animation profile.");
        }

        var table = SkaArchiveCompressionTableResolver.TryResolve(source)
                    ?? throw new InvalidDataException("Remix animation compression tables are missing.");
        // These exact scalar profiles already enforce every allocation/count,
        // and accept only EOF or their authored zero 4-byte alignment tail.
        var animation = SkaFile.Parse(data, table);
        if (animation.BoneTracks.Length != boneCount || animation.CustomKeys.Length != 0
                                                     || !SameEndpoint(animation.Duration, clip.Segment.EndTime))
        {
            throw new InvalidDataException("Remix clip does not match its authored rig/segment.");
        }

        return animation;
    }

    internal static SkaAnimation Rebase(SkaAnimation animation, Segment segment)
    {
        if (!float.IsFinite(segment.StartTime) || !float.IsFinite(segment.EndTime)
                                               || segment.StartTime < 0 || segment.EndTime < segment.StartTime)
        {
            throw new InvalidDataException("Invalid PSP animation time window.");
        }

        if (animation.CustomKeys.Length != 0)
        {
            throw new InvalidDataException("PSP local-segment export does not discard custom animation events.");
        }

        var tracks = new SkaBoneTrack[animation.BoneTracks.Length];
        for (var index = 0; index < tracks.Length; index++)
        {
            var track = animation.BoneTracks[index];
            if (track.TranslationKeys.Length == 0)
            {
                throw new InvalidDataException("Remix CUT profiles require a nonempty T stream for every bone.");
            }

            ValidateTimes(track.RotationKeys.Select(static key => key.Time));
            ValidateTimes(track.TranslationKeys.Select(static key => key.Time));
            foreach (var key in track.RotationKeys)
            {
                _ = Normalize(key.Rotation);
            }

            if (track.TranslationKeys.Any(static key =>
                    !float.IsFinite(key.Translation.X) || !float.IsFinite(key.Translation.Y)
                                                       || !float.IsFinite(key.Translation.Z)))
            {
                throw new InvalidDataException("Invalid PSP translation.");
            }

            var qTimes = WindowTimes(track.RotationKeys.Select(static key => key.Time), segment);
            var tTimes = WindowTimes(track.TranslationKeys.Select(static key => key.Time), segment);
            tracks[index] = new SkaBoneTrack
            {
                BoneIndex = track.BoneIndex,
                BoneNameChecksum = track.BoneNameChecksum,
                // The PSP evaluator writes identity for an empty Q stream.
                // These exact CUT profiles do not authorize an empty T stream.
                RotationKeys = qTimes.Select(time => new SkaRotationKey(time - segment.StartTime,
                    SampleRotation(track.RotationKeys, time))).ToArray(),
                TranslationKeys = tTimes.Select(time => new SkaTranslationKey(time - segment.StartTime,
                    SampleTranslation(track.TranslationKeys, time))).ToArray()
            };
        }

        return new SkaAnimation
        {
            Version = animation.Version,
            Flags = animation.Flags,
            Duration = segment.EndTime - segment.StartTime,
            BoneTracks = tracks
        };
    }

    private static float[] WindowTimes(IEnumerable<float> times, Segment segment)
    {
        return new[] { segment.StartTime }.Concat(times.Where(time =>
                time > segment.StartTime && time < segment.EndTime)).Append(segment.EndTime)
            .Distinct().ToArray();
    }

    internal static Quaternion SampleRotation(SkaRotationKey[] keys, float time)
    {
        if (keys.Length == 0)
        {
            return Quaternion.Identity;
        }

        var next = NextKey(keys, time, static key => key.Time);
        if (next <= 0)
        {
            return Normalize(next == 0 ? keys[0].Rotation : keys[^1].Rotation);
        }

        var previous = keys[next - 1];
        var current = keys[next];
        // Interior samples in the raw and cached PSP evaluators use shortest-path
        // normalized linear interpolation (0x167AC and 0x17F78), not SLERP.
        // This portable sampler also normalizes exact endpoints; native endpoint
        // copies can preserve non-unit Q and need a future affine-motion path.
        // Keep the decoded component lengths until the final normalization:
        // compact rounding can make a source key slightly longer than one.
        _ = Normalize(previous.Rotation);
        _ = Normalize(current.Rotation);
        return Quaternion.Lerp(previous.Rotation, current.Rotation,
            (time - previous.Time) / (current.Time - previous.Time));
    }

    internal static Vector3 SampleTranslation(SkaTranslationKey[] keys, float time)
    {
        var next = NextKey(keys, time, static key => key.Time);
        if (next <= 0)
        {
            return next == 0 ? keys[0].Translation : keys[^1].Translation;
        }

        var previous = keys[next - 1];
        var current = keys[next];
        return Vector3.Lerp(previous.Translation, current.Translation,
            (time - previous.Time) / (current.Time - previous.Time));
    }

    private static Quaternion Normalize(Quaternion value)
    {
        var length = value.LengthSquared();
        if (!float.IsFinite(length) || length <= 0)
        {
            throw new InvalidDataException("Invalid PSP quaternion.");
        }

        return Quaternion.Normalize(value);
    }

    private static int NextKey<T>(T[] keys, float time, Func<T, float> getTime)
    {
        var low = 0;
        var high = keys.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (getTime(keys[middle]) < time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low == keys.Length ? -1 : low;
    }

    private static void ValidateTimes(IEnumerable<float> times)
    {
        var previous = -1f;
        foreach (var time in times)
        {
            if (!float.IsFinite(time) || time < 0 || time <= previous)
            {
                throw new InvalidDataException("PSP keys must have finite, strictly increasing times.");
            }

            previous = time;
        }
    }

    private static bool SameEndpoint(float left, float right)
    {
        return float.IsFinite(left) && float.IsFinite(right)
                                    && Math.Abs(left - right) <=
                                    Math.Max(Math.Abs(MathF.BitIncrement(right) - right) * 2, 1e-6f);
    }

    private static uint AnimationKey(uint objectKey, int segment)
    {
        return unchecked(objectKey + 10u * (uint)segment);
    }

    private static byte[] ReadExact(ArchiveAssetBackend backend, ArchiveEntry entry)
    {
        var data = backend.ReadEntryBytes(entry);
        if (data.LongLength != entry.Size)
        {
            throw new InvalidDataException("Truncated PSP CUT member.");
        }

        return data;
    }

    private static bool TryField(IReadOnlyList<QbStructBuffer.Component> fields, uint key,
        out QbStructBuffer.Component field)
    {
        var matches = fields.Where(field => field.NameChecksum == key).Take(2).ToArray();
        field = matches.Length == 1 ? matches[0] : null!;
        return matches.Length == 1;
    }

    internal sealed record Segment(int Index, float StartTime, float EndTime);

    internal sealed record Clip(PspCutSkinRigResolver.Binding Owner, Segment Segment, ArchiveEntry Entry);

    internal sealed record Map(
        PspCutSkinRigResolver.Map SkinRigs,
        IReadOnlyList<Segment> Segments,
        IReadOnlyList<Clip> Clips);
}
