using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     THUG/THUG2 compressed SKA (USECOMPRESSTABLE): per-bone byte-sized
///     key blobs. THUG2 cutscenes add scalar-table Q components; Remix also
///     uses compact widths while retaining this legacy envelope.
/// </summary>
internal static class SkaCompressedParser
{
    private const uint FlagCompactQuaternionKeys = 1u << 15;
    private const uint FlagSeparateQuaternionTimestamps = 1u << 8;

    internal static bool IsThug2LooseFamily(uint version, uint flags) =>
        version == 1 && flags is 0x06810000u or 0x06834000u or 0x06835000u
            or 0x0683C000u or 0x0683D000u or 0x068B4000u or 0x068B5000u or 0x068BC000u;

    internal static SkaAnimation ParseCompressed(
        ReadOnlySpan<byte> data, uint version, uint flags, float duration,
        SkaCompressTable? compressTable,
        bool requireExactContainer = false)
    {
        const int platformHeaderOffset = 12;
        const int allocationHeaderOffset = platformHeaderOffset + 16;
        const int sizeTablesOffset = allocationHeaderOffset + 8;

        if (data.Length < sizeTablesOffset)
        {
            throw new InvalidDataException("SKA compressed: header is truncated");
        }

        // Remix's complete physical CUT population uses two compact flag
        // families. THUG2 PS2's runtime independently proves scalar lookups
        // WITHOUT compact widths. Keep that separate from THUG's genuinely
        // unsigned byte literals; neither bit 16 nor version 1 means compact.
        // Unknown compact envelopes must not fall through to classic widths.
        var compact = (flags & FlagCompactQuaternionKeys) != 0;
        var retainSourceTicks = version == 1 && flags is 0x06919000u or 0x06919100u;
        var scalar = IsThug2LooseFamily(version, flags) ||
                     (version == 1 && flags is 0x06919000u or 0x06919100u or 0x06911000u or 0x06911100u);
        if (compact && !scalar)
        {
            throw new InvalidDataException(
                $"SKA compressed: unsupported compact family version {version}, flags 0x{flags:X8}");
        }

        if (scalar && (!float.IsFinite(duration) || duration < 0))
        {
            throw new InvalidDataException("SKA scalar compressed: invalid duration");
        }

        var requireExactStreams = requireExactContainer || scalar;
        var off = 12;

        // Platform header (16 bytes): numBones, numQKeys@+4, numTKeys@+8,
        // numCustomAnimKeys@+12.
        var numBonesRaw = BitConverter.ToUInt32(data[off..]);
        var numQKeysRaw = BitConverter.ToUInt32(data[(off + 4)..]);
        var numTKeysRaw = BitConverter.ToUInt32(data[(off + 8)..]);
        var numCustomKeys = BitConverter.ToUInt32(data[(off + 12)..]);
        var sizeTablesEnd = sizeTablesOffset + 4L * numBonesRaw;
        if (numBonesRaw > int.MaxValue || numQKeysRaw > int.MaxValue ||
            numTKeysRaw > int.MaxValue || sizeTablesEnd > data.Length)
        {
            throw new InvalidDataException(
                $"SKA compressed: {numBonesRaw}-bone Q/T size tables overrun file");
        }

        var numBones = (int)numBonesRaw;
        off += 16;

        // Alloc sizes bound the independent Q and T blobs. Per-bone tracks may
        // leave allocation slack, but they must never consume the other blob or
        // bytes following the declared animation data.
        var qAllocSize = BitConverter.ToUInt32(data[off..]);
        var tAllocSize = BitConverter.ToUInt32(data[(off + 4)..]);
        off += 8;

        // Per-bone frame byte sizes
        var perBoneQSize = new int[numBones];
        for (var i = 0; i < numBones; i++)
        {
            perBoneQSize[i] = BitConverter.ToUInt16(data[off..]);
            off += 2;
        }

        var perBoneTSize = new int[numBones];
        for (var i = 0; i < numBones; i++)
        {
            perBoneTSize[i] = BitConverter.ToUInt16(data[off..]);
            off += 2;
        }

        // 4-byte alignment
        if ((off & 3) != 0)
        {
            off += 4 - (off & 3);
        }

        ReadOnlySpan<byte> partialMask = default;
        if (scalar && (flags & SkaFile.FlagPartialAnim) != 0)
        {
            // BonedAnim.cpp plat_read_compressed_stream: original bone count
            // and ceil(N/32) mask words precede Q/T. The interpolation loop
            // tests bit (bone % 32), but always advances that bone's sizes.
            // Tracks are NOT renumbered. Bits beyond original N are ignored
            // (all 87 THUG2 PS2 files actually set those unused high bits).
            if (off > data.Length - 4)
            {
                throw new InvalidDataException("SKA scalar compressed: partial-animation header is truncated");
            }

            var originalBones = BitConverter.ToUInt32(data[off..]);
            var maskBytes = 4L * (((long)originalBones + 31) / 32);
            if (originalBones == 0 || originalBones < numBonesRaw ||
                (long)off + 4 + maskBytes > data.Length)
            {
                throw new InvalidDataException("SKA scalar compressed: partial-animation mask cannot cover its tracks");
            }

            off += 4;
            partialMask = data.Slice(off, (int)maskBytes);
            off += (int)maskBytes;
        }

        var qSizeTotal = perBoneQSize.Sum(static size => (long)size);
        var tSizeTotal = perBoneTSize.Sum(static size => (long)size);
        if (qSizeTotal > qAllocSize || (requireExactStreams && qSizeTotal != qAllocSize))
        {
            throw new InvalidDataException(
                $"SKA compressed: Q size table totals {qSizeTotal} bytes, " +
                $"not compatible with declared allocation {qAllocSize}");
        }

        if (tSizeTotal > tAllocSize || (requireExactStreams && tSizeTotal != tAllocSize))
        {
            throw new InvalidDataException(
                $"SKA compressed: T size table totals {tSizeTotal} bytes, " +
                $"not compatible with declared allocation {tAllocSize}");
        }

        var streamsEnd = off + qAllocSize + tAllocSize;
        if (streamsEnd > data.Length)
        {
            throw new InvalidDataException(
                $"SKA compressed: Q/T blobs end at 0x{streamsEnd:X}, beyond file length 0x{data.Length:X}");
        }

        // Q keyframe data blob
        var qDataStart = off;
        var qDataEnd = (int)(off + qAllocSize);

        // T keyframe data blob
        var tDataStart = qDataEnd;

        // Decode per-bone tracks
        var tracks = new SkaBoneTrack[numBones];
        var qOff = qDataStart;
        var tOff = tDataStart;
        long decodedQKeys = 0;
        long decodedTKeys = 0;

        for (var bone = 0; bone < numBones; bone++)
        {
            List<int>? sourceQTicks = retainSourceTicks ? [] : null;
            List<int>? sourceTTicks = retainSourceTicks ? [] : null;
            List<bool>? sourceQwNegative = retainSourceTicks ? [] : null;
            List<Vector3>? sourceQComponents = retainSourceTicks ? [] : null;
            var qEnd = qOff + perBoneQSize[bone];
            var rotKeys = scalar
                ? SkaScalarQKeyDecoder.Decode(
                    data, ref qOff, qEnd, compact,
                    (flags & FlagSeparateQuaternionTimestamps) != 0,
                    compressTable, "SKA scalar", sourceQTicks, sourceQwNegative, sourceQComponents)
                : SkaCompressedKeyDecoders.DecodeCompressedQKeys(data, ref qOff, qEnd, compressTable);

            var tEnd = tOff + perBoneTSize[bone];
            var transKeys = SkaCompressedKeyDecoders.DecodeCompressedTKeys(
                data, ref tOff, tEnd, compressTable, sourceTTicks);
            decodedQKeys += rotKeys.Length;
            decodedTKeys += transKeys.Length;
            var active = partialMask.IsEmpty ||
                         (BitConverter.ToUInt32(partialMask[(4 * (bone / 32))..]) & (1u << (bone % 32))) != 0;

            tracks[bone] = new SkaBoneTrack
            {
                BoneIndex = bone,
                RotationKeys = active ? rotKeys : [],
                TranslationKeys = active ? transKeys : [],
                SourceRotationTicks = sourceQTicks?.ToArray(),
                SourceTranslationTicks = sourceTTicks?.ToArray(),
                SourceRotationWNegative = sourceQwNegative?.ToArray(),
                SourceRotationComponents = sourceQComponents?.ToArray()
            };
        }

        if (requireExactStreams && (qOff != qDataEnd || tOff != streamsEnd))
        {
            throw new InvalidDataException("SKA compressed: per-bone sizes did not consume the declared Q/T streams");
        }

        if (requireExactStreams && decodedQKeys != numQKeysRaw)
        {
            throw new InvalidDataException(
                $"SKA compressed: decoded {decodedQKeys} Q keys, not the declared {numQKeysRaw}");
        }

        if (requireExactStreams && decodedTKeys != numTKeysRaw)
        {
            throw new InvalidDataException(
                $"SKA compressed: decoded {decodedTKeys} T keys, not the declared {numTKeysRaw}");
        }

        var customStart = checked((int)streamsEnd);
        var customKeys = IsThug2LooseFamily(version, flags)
            ? SkaCustomKeyParser.ParseLegacyTail(data, customStart, numCustomKeys, "SKA compressed", requireExactContainer)
            : SkaCustomKeyParser.ParseLittleEndianExact(data, customStart, numCustomKeys, "SKA compressed",
                !requireExactContainer);

        return new SkaAnimation
        {
            Version = version,
            Flags = flags,
            Duration = duration,
            BoneTracks = tracks,
            CustomKeys = customKeys
        };
    }
}
