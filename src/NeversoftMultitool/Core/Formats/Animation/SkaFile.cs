using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Parser for Neversoft SKA animation files (THPS4/THUG/THUG2).
///     Format reference: THUG source Gfx/BonedAnim.cpp + BonedAnimTypes.h.
///     File layout (USECOMPRESSTABLE path — flags bit 23):
///     <code>
///     [File header]       12 bytes: version(u32) + flags(u32) + duration(float)
///     [Platform header]   16 bytes: numBones(u32) + numQKeys(u32) + numTKeys(u32) + numCustomKeys(u32)
///     [Alloc sizes]        8 bytes: qAllocSize(u32) + tAllocSize(u32)
///     [Per-bone Q sizes]  numBones × u16
///     [Per-bone T sizes]  numBones × u16
///     [4-byte alignment pad]
///     [Q keyframe data]   qAllocSize bytes (variable-length compressed keys)
///     [T keyframe data]   tAllocSize bytes (variable-length compressed keys)
///     </code>
///     File layout (PLATFORM path — flags bit 28):
///     <code>
///     [File header]       12 bytes
///     [Platform header]   16 bytes
///     [Per-bone frames]   numBones × 2 bytes, or × 4 bytes when bit 22 is set
///     [Q keyframe data]   numQKeys × 8 bytes (standard) or × 16 bytes (camera/object)
///     [T keyframe data]   numTKeys × 8 bytes (standard) or × 16 bytes (camera/object)
///     </code>
///     INTERMEDIATE authoring streams (flags bit 30), found inside THUG bare
///     <c>.cut</c> libraries, are dispatched to <see cref="SkaIntermediateParser" />.
/// </summary>
internal static class SkaFile
{
    internal const uint FlagIntermediate = 1u << 30;
    internal const uint FlagUncompressed = 1u << 29;
    internal const uint FlagPlatform = 1u << 28;
    internal const uint FlagCameraData = 1u << 27;
    internal const uint FlagCompressedTime = 1u << 26;

    // bit 26 = compressed-time keys (the decoders infer per-key timing from the
    // header/flag byte, so it isn't gated on); bit 25 = pre-rotated root
    // (neither is consumed by this parser)
    internal const uint FlagUseCompressTable = 1u << 23;
    internal const uint FlagHiResFramePointers = 1u << 22;
    internal const uint FlagPartialAnim = 1u << 19;
    internal const uint FlagObjectAnimData = 1u << 24;

    // THPS3 uses RenderWare rpHAnim instead of Neversoft's BonedAnim engine.
    // Discriminator: flags has bit 31 set, PLATFORM/USECOMPRESSTABLE clear.
    private const uint FlagThps3RpHAnim = 1u << 31;

    /// <summary>Quick check: does this look like a valid SKA file?</summary>
    internal static bool IsSkaFile(ReadOnlySpan<byte> data)
    {
        if (data.Length < 28)
        {
            return false;
        }

        if (SkaNextGenParser.IsNextGenSka(data))
        {
            return true;
        }

        if (SkaThawParser.IsThawSka(data, out _) || SkaDisneyNgc.IsAnimation(data))
        {
            return true;
        }

        var flags = BitConverter.ToUInt32(data[4..]);
        if ((flags & FlagIntermediate) != 0)
        {
            return SkaIntermediateParser.IsIntermediateSka(data);
        }

        return (flags & FlagPlatform) != 0
               || (flags & FlagUseCompressTable) != 0
               || (flags & FlagThps3RpHAnim) != 0;
    }

    /// <summary>
    ///     Header-only probe for animation discovery. Returns duration and bone
    ///     count without decoding keyframes — does not require a compress table.
    ///     <see cref="SkaProbeResult.BoneCount" /> is null when unknown (THPS3,
    ///     where the count is implicit and only the full parser can derive it).
    /// </summary>
    internal static SkaProbeResult? TryProbe(ReadOnlySpan<byte> data)
    {
        if (!IsSkaFile(data))
        {
            return null;
        }

        if (SkaNextGenParser.TryProbe(data, out var nextGenProbe))
        {
            return nextGenProbe;
        }

        if (SkaThawParser.IsThawSka(data, out var thawBigEndian))
        {
            var thawReader = new EndianSpanReader(data, thawBigEndian);
            var thawDuration = thawReader.F32(8);
            if (!IsValidProbeDuration(thawDuration))
            {
                return null;
            }

            return new SkaProbeResult(thawDuration, data[0x0D]);
        }

        if (SkaDisneyNgc.IsAnimation(data))
        {
            var time = BinaryPrimitives.ReadSingleBigEndian(data[8..]);
            return IsValidProbeDuration(time) ? new SkaProbeResult(time, data[15]) : null;
        }

        var flags = BitConverter.ToUInt32(data[4..]);
        var duration = BitConverter.ToSingle(data[8..]);
        if (!IsValidProbeDuration(duration))
        {
            return null;
        }

        // Bare-CUT intermediate SKAs are inspection-only: their embedded
        // skeleton has names/hierarchy but no proven neutral pose. Returning
        // null keeps AnimationDiscovery and the Character Animation tab from
        // advertising them as exportable character clips. The `ska` CLI uses
        // IsSkaFile + Parse directly and writes their JSON inspection view.
        if ((flags & FlagIntermediate) != 0)
        {
            return null;
        }

        if (((flags & FlagPlatform) != 0 || (flags & FlagUseCompressTable) != 0)
            && data.Length >= 16)
        {
            var rawNumBones = BitConverter.ToUInt32(data[12..]);
            if (rawNumBones > int.MaxValue)
            {
                return null;
            }

            var numBones = (int)rawNumBones;
            return new SkaProbeResult(duration, numBones);
        }

        // THPS3 RpHAnim has no explicit bone count in the header; signal "unknown".
        return new SkaProbeResult(duration, null);
    }

    /// <summary>
    ///     Reports whether a structurally recognized SKA declares lookup-table
    ///     compression. Discovery uses this to avoid archive/table resolution
    ///     entirely for platform and THPS3 clips.
    /// </summary>
    internal static bool RequiresCompressionTable(ReadOnlySpan<byte> data)
    {
        if (SkaNextGenParser.TryGetFlags(data, out var nextGenFlags))
        {
            return (nextGenFlags & FlagUseCompressTable) != 0;
        }

        if (SkaThawParser.IsThawSka(data, out var thawBigEndian))
        {
            var flags = thawBigEndian
                ? BinaryPrimitives.ReadUInt32BigEndian(data[4..])
                : BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            return (flags & FlagUseCompressTable) != 0;
        }

        return SkaDisneyNgc.IsAnimation(data) || data.Length >= 8 &&
               (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) & FlagUseCompressTable) != 0;
    }

    private static bool IsValidProbeDuration(float duration)
    {
        return float.IsFinite(duration) && duration >= 0f;
    }

    internal static SkaAnimation Parse(byte[] data, SkaCompressTable? compressTable = null)
    {
        return Parse((ReadOnlySpan<byte>)data, compressTable);
    }

    internal static SkaAnimation Parse(ReadOnlySpan<byte> data, SkaCompressTable? compressTable = null)
    {
        return ParseCore(data, compressTable, false);
    }

    /// <summary>
    ///     Parses a legacy THPS4/THUG-family payload while requiring its
    ///     declared streams and custom-key tail to account for the entire file.
    ///     This is used by filename-scoped container gates such as THPS4 PC DAT.
    /// </summary>
    internal static SkaAnimation ParseLegacyExact(
        ReadOnlySpan<byte> data, SkaCompressTable? compressTable = null)
    {
        return ParseCore(data, compressTable, true);
    }

    private static SkaAnimation ParseCore(
        ReadOnlySpan<byte> data,
        SkaCompressTable? compressTable,
        bool requireExactLegacyContainer)
    {
        // Project 8 / Proving Ground wrap a big-endian THAW-family payload in
        // a 0x20-byte file descriptor and address its four streams by absolute
        // file offsets. Dispatch before ordinary SKA headers: word 0 belongs to
        // the wrapper and is deliberately zero.
        if (SkaNextGenParser.IsNextGenSka(data))
        {
            return SkaNextGenParser.Parse(data, compressTable);
        }

        // THAW-era v0x28 container (LE PS2/PC, BE GC) — version-gated BEFORE
        // the flag dispatch because its flags also carry bit23/bit28 and the
        // THUG-era paths would silently mis-parse the reshaped header.
        if (SkaThawParser.IsThawSka(data, out var thawBigEndian))
        {
            return SkaThawParser.ParseThaw(data, thawBigEndian, compressTable);
        }

        if (SkaDisneyNgc.IsAnimation(data))
        {
            data = SkaDisneyNgc.ToXbox(data);
        }

        // File header (12 bytes)
        var version = BitConverter.ToUInt32(data);
        var flags = BitConverter.ToUInt32(data[4..]);
        var duration = BitConverter.ToSingle(data[8..]);

        if ((flags & FlagIntermediate) != 0)
        {
            return SkaIntermediateParser.Parse(data);
        }

        if ((flags & FlagUseCompressTable) != 0)
        {
            return SkaCompressedParser.ParseCompressed(
                data, version, flags, duration, compressTable, requireExactLegacyContainer);
        }

        if ((flags & FlagPlatform) != 0)
        {
            return SkaPlatformParser.ParsePlatform(
                data, version, flags, duration, requireExactLegacyContainer);
        }

        if ((flags & FlagThps3RpHAnim) != 0)
        {
            return SkaThps3Parser.ParseThps3(data, version, flags, duration);
        }

        throw new InvalidDataException(
            $"SKA: unrecognized flags 0x{flags:X8} (neither PLATFORM nor USECOMPRESSTABLE nor THPS3)");
    }

    /// <summary>
    ///     Parse a candidate for character/default-pose export. INTERMEDIATE
    ///     authoring streams are valid inspection inputs but lack a proven bind
    ///     pose, so they deliberately return null from every character route.
    /// </summary>
    internal static SkaAnimation? ParseExportableCharacterAnimation(
        ReadOnlySpan<byte> data, SkaCompressTable? compressTable = null)
    {
        if (!IsSkaFile(data))
        {
            return null;
        }

        var animation = Parse(data, compressTable);
        return animation.IsIntermediateFormat ? null : animation;
    }

    /// <summary>
    ///     Reconstruct unit quaternion W from X,Y,Z (sign from signBit), then
    ///     conjugate: the engine's QuatVecToMatrix uses q* (matches
    ///     Ps2SkeletonFile so animation and skeleton share one convention).
    /// </summary>
    internal static Quaternion ReconstructQuat(float x, float y, float z, bool signBit)
    {
        // Components are integer multiples of 1/16384, so any nonzero record has
        // magnitude >= (1/16384)^2 ~ 3.7e-9; below that the record is the exact
        // zero sentinel -> canonical identity (never the signBit's (0,0,0,-1)).
        var lengthSq = x * x + y * y + z * z;
        if (lengthSq < 1e-9f)
        {
            return Quaternion.Identity;
        }

        var sum = 1f - lengthSq;
        var w = sum > 0 ? MathF.Sqrt(sum) : 0f;
        if (signBit)
        {
            w = -w;
        }

        return Quaternion.Conjugate(new Quaternion(x, y, z, w));
    }
}
