using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     THPS3 RenderWare rpHAnim SKA: raw Q/T record tables with runtime
///     bone-track assignment via the prev-chain / time-order heuristics.
/// </summary>
internal static class SkaThps3Parser
{
    internal static SkaAnimation ParseThps3(
        ReadOnlySpan<byte> data, uint version, uint flags, float duration)
    {
        const int headerSize = 28;
        const int preQMetadata = 12;
        const int qtPadding = 4;
        const int qRecordSize = 24;
        const int translationRecordSize = 20;

        var rawNumQKeys = BitConverter.ToUInt32(data[12..]);
        var rawNumTKeys = BitConverter.ToUInt32(data[16..]);
        if (rawNumQKeys > int.MaxValue || rawNumTKeys > int.MaxValue)
        {
            throw new InvalidDataException(
                $"THPS3 SKA key counts are too large: Q={rawNumQKeys}, T={rawNumTKeys}.");
        }

        var numQKeys = (int)rawNumQKeys;
        var declaredTKeys = (int)rawNumTKeys;

        // Actual Q records stored = numQKeys - 1 (header over-counts by 1).
        // A 4-byte field sits between Q and T — purpose unknown, possibly a
        // trailing end-of-Q marker baked into the allocation.
        var qActual = Math.Max(0, numQKeys - 1);
        var qStart = headerSize + preQMetadata;
        var qEnd64 = qStart + (long)qActual * qRecordSize;
        var tStart64 = qEnd64 + qtPadding;
        if (tStart64 > data.Length)
        {
            throw new InvalidDataException(
                $"THPS3 SKA Q table needs {tStart64} bytes, but the file has {data.Length}.");
        }

        var tStart = (int)tStart64;
        // Don't crash on short files — cap numTKeys to what actually fits.
        var numTKeys = Math.Min(declaredTKeys, (data.Length - tStart) / translationRecordSize);

        var (qKeys, qSentinels) = ReadThps3Records(data, qStart, qActual, qRecordSize, ThpsRecordKind.Q);
        var (tKeys, tSentinels) = ReadThps3Records(data, tStart, numTKeys, translationRecordSize, ThpsRecordKind.T);

        var tTracksByBone = AssignBonesByPrevChain(tKeys, tSentinels, translationRecordSize);
        var qRuntimeTrackCount = Math.Max(0, (tTracksByBone.Length > 0 ? tTracksByBone.Length : qSentinels.Count) - 1);
        var qTracksByNonRootBone = AssignThps3RuntimeQTracks(qKeys, qRuntimeTrackCount, duration);

        // The runtime Q blob contains tracks for bones 1..N only. Bone 0/root
        // has implicit identity rotation; translations still include root.
        var numBones = Math.Max(tTracksByBone.Length, qTracksByNonRootBone.Length + 1);

        // Build per-bone tracks. Bones without a T track get an empty array.
        var tracks = new SkaBoneTrack[numBones];
        for (var bone = 0; bone < numBones; bone++)
        {
            var rot = bone > 0 && bone - 1 < qTracksByNonRootBone.Length
                ? qTracksByNonRootBone[bone - 1]
                : [];
            var dedupedRot = DedupByTimeKeepFirst(rot);
            var rotKeys = new SkaRotationKey[dedupedRot.Count];
            for (var k = 0; k < dedupedRot.Count; k++)
            {
                var src = dedupedRot[k];
                var q = Quaternion.Normalize(new Quaternion(src.X, src.Y, src.Z, src.W));
                rotKeys[k] = new SkaRotationKey(src.Time, q);
            }

            Array.Sort(rotKeys, (a, b) => a.Time.CompareTo(b.Time));

            var trans = bone < tTracksByBone.Length ? tTracksByBone[bone] : [];
            var dedupedTrans = DedupByTimeKeepFirst(trans);
            var transKeys = new SkaTranslationKey[dedupedTrans.Count];
            for (var k = 0; k < dedupedTrans.Count; k++)
            {
                var src = dedupedTrans[k];
                transKeys[k] = new SkaTranslationKey(src.Time, new Vector3(src.X, src.Y, src.Z));
            }

            Array.Sort(transKeys, (a, b) => a.Time.CompareTo(b.Time));

            tracks[bone] = new SkaBoneTrack
            {
                BoneIndex = bone,
                RotationKeys = rotKeys,
                TranslationKeys = transKeys
            };
        }

        return new SkaAnimation
        {
            Version = version,
            Flags = flags,
            Duration = duration,
            BoneTracks = tracks,
            HasCompleteThps3Payload = rawNumQKeys > 0 &&
                tStart64 + (long)declaredTKeys * translationRecordSize == data.Length
        };
    }

    // THPS3 SKA files authored in the Maya exporter can contain multiple
    // records at the same timestamp for a track. Runtime evidence favors the
    // first serialized value for a timestamp; dropping later duplicates also
    // prevents glTF interpolation from passing through stale intermediate keys.
    private static List<ThpsRawKey> DedupByTimeKeepFirst(ThpsRawKey[] keys)
    {
        if (keys.Length <= 1)
        {
            return [.. keys];
        }

        // Group by rounded timestamp; within each group pick the LOWEST RecIndex
        // (first-inserted = most "canonical" value in the authoring tool's history).
        // Tried HIGHEST first but bone rotations still looked spasmy; FIRST tends
        // to produce smoother keyframe transitions in practice.
        var byTime = new Dictionary<long, ThpsRawKey>();
        foreach (var k in keys)
        {
            var bucket = (long)MathF.Round(k.Time * 60f);
            if (!byTime.TryGetValue(bucket, out var existing) || k.RecIndex < existing.RecIndex)
            {
                byTime[bucket] = k;
            }
        }

        return byTime.Values.ToList();
    }

    private static ThpsRawKey[][] AssignThps3RuntimeQTracks(
        ThpsRawKey[] keys, int trackCount, float duration)
    {
        if (trackCount <= 0)
        {
            return [];
        }

        var result = new List<ThpsRawKey>[trackCount];
        for (var track = 0; track < trackCount; track++)
        {
            result[track] = [];
        }

        var initialCount = Math.Min(trackCount, keys.Length);
        for (var i = 0; i < initialCount; i++)
        {
            result[i].Add(keys[i]);
        }

        if (keys.Length <= trackCount)
        {
            return result.Select(static track => track.ToArray()).ToArray();
        }

        // The game omits the root/end marker from the loaded Q blob. For the
        // skater rig this is record 28: identity at animation duration.
        var start = IsImplicitRootQMarker(keys[trackCount], duration)
            ? trackCount + 1
            : trackCount;

        for (var i = start; i < keys.Length; i++)
        {
            var key = keys[i];
            var bestTrack = -1;
            var bestTime = 0f;

            for (var track = 0; track < result.Length; track++)
            {
                if (result[track].Count == 0)
                {
                    bestTrack = track;
                    break;
                }

                var lastTime = result[track][^1].Time;
                if (lastTime > key.Time + 0.0001f)
                {
                    continue;
                }

                if (bestTrack < 0 || lastTime < bestTime - 0.0001f)
                {
                    bestTrack = track;
                    bestTime = lastTime;
                }
            }

            if (bestTrack < 0)
            {
                bestTrack = FindTrackWithLowestLastTime(result);
            }

            result[bestTrack].Add(key);
        }

        return result.Select(static track => track.ToArray()).ToArray();
    }

    private static bool IsImplicitRootQMarker(ThpsRawKey key, float duration)
    {
        const float qTolerance = 0.0001f;
        const float timeTolerance = 1f / 30f;

        return MathF.Abs(key.X) <= qTolerance
               && MathF.Abs(key.Y) <= qTolerance
               && MathF.Abs(key.Z) <= qTolerance
               && MathF.Abs(MathF.Abs(key.W) - 1f) <= qTolerance
               && MathF.Abs(key.Time - duration) <= timeTolerance;
    }

    private static int FindTrackWithLowestLastTime(List<ThpsRawKey>[] tracks)
    {
        var bestTrack = 0;
        var bestTime = tracks[0].Count > 0 ? tracks[0][^1].Time : float.NegativeInfinity;
        for (var track = 1; track < tracks.Length; track++)
        {
            var lastTime = tracks[track].Count > 0 ? tracks[track][^1].Time : float.NegativeInfinity;
            if (lastTime < bestTime)
            {
                bestTrack = track;
                bestTime = lastTime;
            }
        }

        return bestTrack;
    }

    private static (ThpsRawKey[] keys, List<int> sentinelIndices) ReadThps3Records(
        ReadOnlySpan<byte> data, int start, int count, int stride, ThpsRecordKind trackKind)
    {
        var keys = new ThpsRawKey[count];
        var sentinels = new List<int>();

        for (var i = 0; i < count; i++)
        {
            var off = start + i * stride;
            int prev;
            float x, y, z, w = 0f, time;

            if (trackKind == ThpsRecordKind.Q)
            {
                // Q: prev(4) + quat(16) + time(4)
                prev = BitConverter.ToInt32(data[off..]);
                x = BitConverter.ToSingle(data[(off + 4)..]);
                y = BitConverter.ToSingle(data[(off + 8)..]);
                z = BitConverter.ToSingle(data[(off + 12)..]);
                w = BitConverter.ToSingle(data[(off + 16)..]);
                time = BitConverter.ToSingle(data[(off + 20)..]);
            }
            else
            {
                // T: trans(12) + time(4) + prev(4)
                x = BitConverter.ToSingle(data[off..]);
                y = BitConverter.ToSingle(data[(off + 4)..]);
                z = BitConverter.ToSingle(data[(off + 8)..]);
                time = BitConverter.ToSingle(data[(off + 12)..]);
                prev = BitConverter.ToInt32(data[(off + 16)..]);
            }

            var finite = trackKind == ThpsRecordKind.Q
                ? float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) &&
                  float.IsFinite(w) && float.IsFinite(time)
                : float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) &&
                  float.IsFinite(time);
            if (!finite)
            {
                throw new InvalidDataException(
                    $"THPS3 SKA {trackKind} key {i} contains a non-finite component.");
            }

            keys[i] = new ThpsRawKey(x, y, z, w, time, prev, i);

            // Sentinel = prev doesn't land on an earlier record in this array.
            // Valid prev: non-negative, a multiple of stride, and < (i * stride).
            var isSentinel = prev < 0 || prev >= i * stride || prev % stride != 0;
            if (isSentinel)
            {
                sentinels.Add(i);
            }
        }

        return (keys, sentinels);
    }

    private static ThpsRawKey[][] AssignBonesByPrevChain(
        ThpsRawKey[] keys, List<int> sentinelIndices, int stride)
    {
        var numBones = sentinelIndices.Count;
        if (numBones == 0)
        {
            return [];
        }

        var boneOf = new int[keys.Length];
        var sentinelRank = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            if (sentinelRank < sentinelIndices.Count && sentinelIndices[sentinelRank] == i)
            {
                boneOf[i] = sentinelRank++;
            }
            else
            {
                var prevIdx = keys[i].Prev / stride;
                if (prevIdx < 0 || prevIdx >= i)
                {
                    // Degenerate — treat as new bone rather than crashing.
                    boneOf[i] = -1;
                }
                else
                {
                    boneOf[i] = boneOf[prevIdx];
                }
            }
        }

        var result = new List<ThpsRawKey>[numBones];
        for (var b = 0; b < numBones; b++)
        {
            result[b] = [];
        }

        for (var i = 0; i < keys.Length; i++)
        {
            if (boneOf[i] >= 0 && boneOf[i] < numBones)
            {
                result[boneOf[i]].Add(keys[i]);
            }
        }

        var arr = new ThpsRawKey[numBones][];
        for (var b = 0; b < numBones; b++)
        {
            arr[b] = result[b].ToArray();
        }

        return arr;
    }

    /// <summary>
    ///     Parse THPS3 PS2 SKA format (RenderWare rpHAnim variant).
    ///     File layout (verified on Bird_A_Flap 524 B + Crowd_A_CrowdClap 6844 B):
    ///     <code>
    ///     [File header]       28 bytes: version(u32) + flags(u32) + duration(f32)
    ///                                   + numQKeys(u32) + numTKeys(u32) + unk[2](u32)
    ///     [Pre-Q metadata]    12 bytes: reserved (possibly interpolation-scheme ID)
    ///     [Q keyframes]       (numQKeys − 1) × 24 B: prev(i32) + quat(4×f32) + time(f32)
    ///     [T keyframes]       numTKeys × 20 B: trans(3×f32) + time(f32) + prev(i32)
    ///     [Trailing pad]      4 bytes
    ///     </code>
    ///     T uses <c>prev-at-end</c>. numQKeys is always 1 greater than the
    ///     actual stored record count (RW allocates an extra slot at serialise
    ///     time). T <c>prev</c> is a byte offset back into the array, chaining
    ///     same-bone keys. A bone's first T key has <c>prev</c> set to a
    ///     per-file sentinel value (an uninitialised pointer from RW's writer).
    ///     Q <c>prev</c> does not identify runtime bone tracks; the game loads
    ///     Q records into non-root bone tracks using serialized time order.
    ///     Record strides and field offsets were confirmed against the THPS3
    ///     PS2 in-memory interpolator (FUN_00230f68 / FUN_00231048 at
    ///     SLUS_200.13 +0x230F68): 0x18 stride for Q, 0x14 stride for T,
    ///     Hamilton product composing quat.w via <c>pfVar[3]</c>.
    /// </summary>
    private readonly record struct ThpsRawKey(float X, float Y, float Z, float W, float Time, int Prev, int RecIndex);

    private enum ThpsRecordKind
    {
        Q,
        T
    }
}
