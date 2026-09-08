using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

/// <summary>
///     Parser for cross-platform skeleton files (.ske).
///     Two sub-formats confirmed via binary analysis of 154 files:
///     THPS4: checksum(u32) + numBones(u32) + 3 name tables. Size = 8 + N×12. No neutral poses.
///     THUG/THUG2: checksum(u32) + version(u32) + flags(u32) + numBones(u32) + 3 name tables + neutral poses.
///     Size = 16 + N×44, with optional trailing null-terminated build timestamp string.
///     Unlike Ps2SkeletonFile (.ske.ps2) which starts directly with version,
///     the cross-platform format prepends a name checksum.
///     Discrimination: THUG/THUG2 have checksum=0x222756D5, version=2, flags=0 (constant).
///     THPS4 has per-skeleton checksum and numBones directly at offset 4.
/// </summary>
public static class SkeletonFile
{
    public static Ps2Skeleton Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    public static Ps2Skeleton Parse(byte[] data)
    {
        if (data.Length < 8)
        {
            throw new InvalidDataException("File too small for skeleton data");
        }

        // THAW-generation skeletons (LE PS2/PC, BE GC) have an exact structural
        // gate that cannot match the THUG/THPS4 layouts — try it first.
        if (ThawSkeletonFile.IsThawSkeleton(data))
        {
            return ThawSkeletonFile.Parse(data);
        }

        // Try THUG/THUG2 format first: checksum + version(2) + flags(0) + numBones + data [+ timestamp]
        if (data.Length >= 16 && TryParseThugFormat(data, out var skeleton))
        {
            return skeleton;
        }

        // Cutscene .ske extracted from a .cut library: identical to THUG but with the
        // leading checksum dropped (the .cut TOC name key supplies it), so version(2) +
        // flags(0) + numBones + data. Size = 12 + N×44 vs standalone's 16 + N×44.
        if (data.Length >= 12 && TryParseCutsceneThugFormat(data, out skeleton))
        {
            return skeleton;
        }

        // Try THPS4 format: checksum + numBones + 3 name tables (no poses)
        if (TryParseThps4Format(data, out skeleton))
        {
            return skeleton;
        }

        throw new InvalidDataException(
            $"Unrecognized cross-platform skeleton format (size={data.Length})");
    }

    private static bool TryParseThps4Format(byte[] data, out Ps2Skeleton skeleton)
    {
        skeleton = null!;

        var numBones = BitConverter.ToInt32(data, 4);
        if (numBones <= 0 || numBones > 256)
        {
            return false;
        }

        var expectedSize = 8 + numBones * 12;
        if (data.Length != expectedSize)
        {
            return false;
        }

        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);

        _ = r.ReadUInt32(); // checksum
        _ = r.ReadInt32(); // numBones (already read above)

        // Read name tables
        var boneNames = ReadUInt32Array(r, numBones);
        var parentNames = ReadUInt32Array(r, numBones);
        var flipNames = ReadUInt32Array(r, numBones);

        // Build hierarchy
        var nameToIndex = BuildNameIndex(boneNames);
        var bones = new Ps2Bone[numBones];

        for (var i = 0; i < numBones; i++)
        {
            var parentIndex = ResolveParent(i, parentNames[i], nameToIndex);
            bones[i] = new Ps2Bone
            {
                NameChecksum = boneNames[i],
                ParentChecksum = parentNames[i],
                FlipChecksum = flipNames[i],
                ParentIndex = parentIndex,
                LocalRotation = Quaternion.Identity,
                LocalTranslation = Vector3.Zero,
                InverseBindMatrix = Matrix4x4.Identity
            };
        }

        skeleton = new Ps2Skeleton { Version = 1, Flags = 0, Bones = bones };
        return true;
    }

    private static bool TryParseThugFormat(byte[] data, out Ps2Skeleton skeleton)
    {
        skeleton = null!;

        var version = BitConverter.ToInt32(data, 4);
        if (version < 2 || version > 10)
        {
            return false;
        }

        var flags = BitConverter.ToInt32(data, 8);
        var numBones = BitConverter.ToInt32(data, 12);
        if (numBones < 0 || numBones > 256)
        {
            return false;
        }

        // Zero-bone stubs ship in retail data (THUG travis250.ske is a bare 16-byte header).
        // Only accept them with the constant THUG checksum + zero flags so arbitrary data
        // can't masquerade as an empty skeleton.
        if (numBones == 0 && (BitConverter.ToUInt32(data, 0) != 0x222756D5 || flags != 0))
        {
            return false;
        }

        // Bone data size: 3 name tables (N×4 each) + neutral poses (N × (quat(16) + vec(16)))
        var boneDataSize = numBones * 12 + numBones * 32;
        // Standalone: checksum(4) + version(4) + flags(4) + numBones(4) header
        var expectedMinSize = 16 + boneDataSize;

        // File may have trailing timestamp string — allow extra bytes
        if (data.Length < expectedMinSize)
        {
            return false;
        }

        if (data.Length > expectedMinSize && data[^1] != 0)
        {
            return false;
        }

        skeleton = BuildThugSkeleton(data, 16, version, flags, numBones);
        return true;
    }

    /// <summary>
    ///     Cutscene .ske variant (from a .cut library): THUG layout with the leading
    ///     checksum dropped, i.e. version(2) + flags(0) + numBones + tables + poses.
    ///     Gated exactly (version==2, flags==0, size==12+N×44) so it can't shadow the
    ///     standalone format, whose first field is a non-2 checksum.
    /// </summary>
    internal static bool TryParseCutsceneThugFormat(byte[] data, out Ps2Skeleton skeleton)
    {
        skeleton = null!;

        var version = BitConverter.ToInt32(data, 0);
        var flags = BitConverter.ToInt32(data, 4);
        var numBones = BitConverter.ToInt32(data, 8);
        if (version != 2 || flags != 0 || numBones is <= 0 or > 256)
        {
            return false;
        }

        // version(4) + flags(4) + numBones(4) header + 3 name tables + neutral poses
        if (data.Length != 12 + numBones * 44)
        {
            return false;
        }

        skeleton = BuildThugSkeleton(data, 12, version, flags, numBones);
        return true;
    }

    private static Ps2Skeleton BuildThugSkeleton(byte[] data, int bodyOffset, int version, int flags, int numBones)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        ms.Position = bodyOffset;

        // Read name tables
        var boneNames = ReadUInt32Array(r, numBones);
        var parentNames = ReadUInt32Array(r, numBones);
        var flipNames = ReadUInt32Array(r, numBones);

        // Build hierarchy
        var nameToIndex = BuildNameIndex(boneNames);

        // Read neutral poses and compute inverse bind matrices
        // Same algorithm as Ps2SkeletonFile.Parse() lines 54-109
        var bones = new Ps2Bone[numBones];
        var inverseBindMatrices = new Matrix4x4[numBones];

        for (var i = 0; i < numBones; i++)
        {
            var qx = r.ReadSingle();
            var qy = r.ReadSingle();
            var qz = r.ReadSingle();
            var qw = r.ReadSingle();

            var tx = r.ReadSingle();
            var ty = r.ReadSingle();
            var tz = r.ReadSingle();
            _ = r.ReadSingle(); // W (unused)

            if (!float.IsFinite(qx) || !float.IsFinite(qy) || !float.IsFinite(qz) || !float.IsFinite(qw) ||
                !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(tz))
            {
                throw new InvalidDataException(
                    $"Bone {i} neutral pose contains non-finite values");
            }

            // QuatVecToMatrix conjugates the quaternion (see Ps2SkeletonFile.cs)
            var quat = Quaternion.Conjugate(new Quaternion(qx, qy, qz, qw));
            var translation = new Vector3(tx, ty, tz);

            var neutralPoseMatrix = Matrix4x4.CreateFromQuaternion(quat)
                                    * Matrix4x4.CreateTranslation(translation);

            var parentIndex = ResolveParent(i, parentNames[i], nameToIndex);

            if (parentIndex >= 0)
            {
                if (!Matrix4x4.Invert(inverseBindMatrices[parentIndex], out var parentForward)
                    || !IsFinite(parentForward))
                {
                    throw new InvalidDataException(
                        $"Bone {i} parent neutral transform is singular or non-finite");
                }

                neutralPoseMatrix *= parentForward;

                neutralPoseMatrix.M14 = 0f;
                neutralPoseMatrix.M24 = 0f;
                neutralPoseMatrix.M34 = 0f;
                neutralPoseMatrix.M44 = 1f;
            }

            // Finite serialized components can still produce a singular matrix
            // or overflow during hierarchy composition. Never publish NaN binds
            // or repair the authored quaternion by normalizing it.
            if (!IsFinite(neutralPoseMatrix)
                || !Matrix4x4.Invert(neutralPoseMatrix, out var inverseBind)
                || !IsFinite(inverseBind))
            {
                throw new InvalidDataException(
                    $"Bone {i} neutral transform is singular or non-finite");
            }

            inverseBindMatrices[i] = inverseBind;

            bones[i] = new Ps2Bone
            {
                NameChecksum = boneNames[i],
                ParentChecksum = parentNames[i],
                FlipChecksum = flipNames[i],
                ParentIndex = parentIndex,
                LocalRotation = quat,
                LocalTranslation = translation,
                InverseBindMatrix = inverseBind
            };
        }

        // Remaining bytes (if any) are a null-terminated build timestamp string — ignored

        return new Ps2Skeleton { Version = version, Flags = flags, Bones = bones };
    }

    private static bool IsFinite(Matrix4x4 value)
    {
        return float.IsFinite(value.M11) && float.IsFinite(value.M12)
                                         && float.IsFinite(value.M13) && float.IsFinite(value.M14)
                                         && float.IsFinite(value.M21) && float.IsFinite(value.M22)
                                         && float.IsFinite(value.M23) && float.IsFinite(value.M24)
                                         && float.IsFinite(value.M31) && float.IsFinite(value.M32)
                                         && float.IsFinite(value.M33) && float.IsFinite(value.M34)
                                         && float.IsFinite(value.M41) && float.IsFinite(value.M42)
                                         && float.IsFinite(value.M43) && float.IsFinite(value.M44);
    }

    private static uint[] ReadUInt32Array(BinaryReader r, int count)
    {
        var arr = new uint[count];
        for (var i = 0; i < count; i++)
        {
            arr[i] = r.ReadUInt32();
        }

        return arr;
    }

    private static Dictionary<uint, int> BuildNameIndex(uint[] boneNames)
    {
        var map = new Dictionary<uint, int>(boneNames.Length);
        for (var i = 0; i < boneNames.Length; i++)
        {
            map[boneNames[i]] = i;
        }

        return map;
    }

    private static int ResolveParent(int boneIndex, uint parentChecksum, Dictionary<uint, int> nameToIndex)
    {
        if (boneIndex == 0 || parentChecksum == 0)
        {
            return -1;
        }

        return nameToIndex.TryGetValue(parentChecksum, out var pi) ? pi : -1;
    }
}
