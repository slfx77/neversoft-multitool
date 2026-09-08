using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     The exact Remix CUT SKE envelope and PSP neutral-matrix loader arithmetic.
///     This is deliberately separate from the shared legacy SKE parser: the PSP
///     loader uses a transpose-based affine inverse even for non-unit authored
///     quaternions, for which it is not the mathematical inverse.
/// </summary>
internal static class PspCutSkeletonFile
{
    internal static bool TryParse(byte[] data, out Ps2Skeleton skeleton)
    {
        skeleton = null!;
        if (data.Length < 12
            || BinaryPrimitives.ReadInt32LittleEndian(data) != 2
            || BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) != 0)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        if (count is <= 0 or > 256 || data.Length != 12 + 44 * count)
        {
            return false;
        }

        var names = new uint[count];
        var nameIndices = new Dictionary<uint, int>(count);
        for (var i = 0; i < count; i++)
        {
            names[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + 4 * i));
            if (names[i] == 0 || !nameIndices.TryAdd(names[i], i))
            {
                return false;
            }
        }

        var bones = new Ps2Bone[count];
        for (var i = 0; i < count; i++)
        {
            var parentName = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + 4 * count + 4 * i));
            var flipName = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + 8 * count + 4 * i));
            var parentIndex = -1;
            // The executable special-cases bone zero, then resolves every other
            // parent by its serialized name. Only the ordered, single-root
            // hierarchy observed in all 649 physical Remix CUT SKEs is admitted.
            if (i == 0
                    ? parentName != 0
                    : !nameIndices.TryGetValue(parentName, out parentIndex) || parentIndex >= i)
            {
                return false;
            }

            var pose = data.AsSpan(12 + 12 * count + 32 * i, 32);
            var rotation = Quaternion.Conjugate(new Quaternion(
                ReadFloat(pose), ReadFloat(pose[4..]), ReadFloat(pose[8..]), ReadFloat(pose[12..])));
            var translation = new Vector3(ReadFloat(pose[16..]), ReadFloat(pose[20..]), ReadFloat(pose[24..]));
            // Serialized translation W is unused by the loader. Do not normalize
            // Q: ja_voltraman's Megabeast neutral bone 33 has |Q|^2 = 0.5458803.
            if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y)
                                            || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W)
                                            || !float.IsFinite(translation.X) || !float.IsFinite(translation.Y)
                                            || !float.IsFinite(translation.Z))
            {
                return false;
            }

            var neutral = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            if (parentIndex >= 0)
            {
                // BOOT.BIN 0x2666C..0x26684 obtains the parent's forward matrix
                // with InvertUniform; 0x266A8 multiplies local * parent-forward.
                neutral *= InvertUniform(bones[parentIndex].InverseBindMatrix);
                neutral.M14 = neutral.M24 = neutral.M34 = 0f;
                neutral.M44 = 1f;
            }

            var inverseBind = InvertUniform(neutral); // BOOT.BIN 0x266E0..0x266F8
            // General inversion is a validity check only, never the published
            // IBM or an input to the recurrence. Keep singular/overflowing rigs
            // out of the skinning writer without repairing their authored pose.
            if (!IsFinite(neutral) || !IsFinite(inverseBind)
                                   || !Matrix4x4.Invert(inverseBind, out var checkedInverse) ||
                                   !IsFinite(checkedInverse))
            {
                return false;
            }

            bones[i] = new Ps2Bone
            {
                NameChecksum = names[i],
                ParentChecksum = parentName,
                FlipChecksum = flipName,
                ParentIndex = parentIndex,
                LocalRotation = rotation,
                LocalTranslation = translation,
                InverseBindMatrix = inverseBind
            };
        }

        skeleton = new Ps2Skeleton { Version = 2, Flags = 0, Bones = bones };
        return true;
    }

    /// <summary>
    ///     PSP InvertUniform: transpose the upper 3x3 and use -t * transpose(R).
    ///     No determinant/scale division occurs. For non-rigid matrices this is
    ///     intentionally not an algebraic inverse, and applying it twice need
    ///     not restore the original translation. Input must be finite affine.
    /// </summary>
    internal static Matrix4x4 InvertUniform(Matrix4x4 value)
    {
        return new Matrix4x4(
            value.M11, value.M21, value.M31, 0f,
            value.M12, value.M22, value.M32, 0f,
            value.M13, value.M23, value.M33, 0f,
            -(value.M41 * value.M11 + value.M42 * value.M12 + value.M43 * value.M13),
            -(value.M41 * value.M21 + value.M42 * value.M22 + value.M43 * value.M23),
            -(value.M41 * value.M31 + value.M42 * value.M32 + value.M43 * value.M33), 1f);
    }

    private static float ReadFloat(ReadOnlySpan<byte> data)
    {
        return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data));
    }

    private static bool IsFinite(Matrix4x4 value)
    {
        return float.IsFinite(value.M11) && float.IsFinite(value.M12) && float.IsFinite(value.M13) &&
               float.IsFinite(value.M14)
               && float.IsFinite(value.M21) && float.IsFinite(value.M22) && float.IsFinite(value.M23) &&
               float.IsFinite(value.M24)
               && float.IsFinite(value.M31) && float.IsFinite(value.M32) && float.IsFinite(value.M33) &&
               float.IsFinite(value.M34)
               && float.IsFinite(value.M41) && float.IsFinite(value.M42) && float.IsFinite(value.M43) &&
               float.IsFinite(value.M44);
    }
}
