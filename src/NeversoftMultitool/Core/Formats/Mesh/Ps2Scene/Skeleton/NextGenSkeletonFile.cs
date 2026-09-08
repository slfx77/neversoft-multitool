using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

/// <summary>
///     Project 8 / Proving Ground Xbox 360 and PS3 skeleton reader. Both
///     platforms ship the same big-endian, offset-addressed payload:
///     <code>
///     0x00  u16 version = 1, u16 headerSize = 0x30, u32 numBones
///     0x08  u32[2] zero
///     0x10  offsets: names, parents, flips, flip indices, flags, matrices,
///                    translations, quaternions
///     0x30  vec4[N] local translations
///           vec4[N] serialized rotations (not consumed; convention unproven)
///           mat4[N] inverse bind matrices
///           u32[N] names, parents, flips, flip indices
///           u8[N] flags, then zero padding to four bytes
///     </code>
///     Local transforms are derived from inverse bind matrices using the same
///     row-vector relation as THAW: local = inverse(IBM_bone) * IBM_parent.
/// </summary>
public static class NextGenSkeletonFile
{
    private const int HeaderSize = 0x30;
    private const int MaxBones = 256;
    private const float TranslationTolerance = 0.001f;

    /// <summary>Strict structural gate for the later big-endian layout.</summary>
    public static bool IsNextGenSkeleton(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return TryReadLayout(data, out _);
    }

    public static Ps2Skeleton Parse(string filePath)
    {
        return Parse(File.ReadAllBytes(filePath));
    }

    public static Ps2Skeleton Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!TryReadLayout(data, out var layout))
        {
            throw new InvalidDataException(
                "Not a Project 8/Proving Ground next-generation skeleton (exact gate failed)");
        }

        var reader = new EndianSpanReader(data, true);
        var names = new uint[layout.NumBones];
        var parents = new uint[layout.NumBones];
        var nameToIndex = new Dictionary<uint, int>(layout.NumBones);
        var inverseBinds = new Matrix4x4[layout.NumBones];

        for (var index = 0; index < layout.NumBones; index++)
        {
            names[index] = reader.U32(layout.NamesOffset + index * 4);
            parents[index] = reader.U32(layout.ParentsOffset + index * 4);
            nameToIndex.Add(names[index], index);
            inverseBinds[index] = ReadMatrix(reader, layout.MatrixOffset + index * 64);
        }

        var bones = new Ps2Bone[layout.NumBones];
        for (var index = 0; index < bones.Length; index++)
        {
            var parentIndex = parents[index] == 0
                ? -1
                : nameToIndex[parents[index]];

            Matrix4x4.Invert(inverseBinds[index], out var world);
            var local = parentIndex >= 0
                ? world * inverseBinds[parentIndex]
                : world;

            bones[index] = new Ps2Bone
            {
                NameChecksum = names[index],
                ParentChecksum = parents[index],
                FlipChecksum = reader.U32(layout.FlipsOffset + index * 4),
                ParentIndex = parentIndex,
                LocalRotation = Quaternion.Normalize(
                    Quaternion.CreateFromRotationMatrix(local)),
                LocalTranslation = local.Translation,
                InverseBindMatrix = inverseBinds[index]
            };
        }

        return new Ps2Skeleton
        {
            // Ps2Skeleton version 2 denotes a rig with a complete bind pose.
            Version = 2,
            Flags = 0,
            Bones = bones
        };
    }

    private static bool TryReadLayout(byte[] data, out Layout layout)
    {
        layout = default;
        if (data.Length < HeaderSize)
        {
            return false;
        }

        var reader = new EndianSpanReader(data, true);
        if (reader.U16(0) != 1 || reader.U16(2) != HeaderSize ||
            reader.U32(8) != 0 || reader.U32(12) != 0)
        {
            return false;
        }

        var rawNumBones = reader.U32(4);
        if (rawNumBones is 0 or > MaxBones)
        {
            return false;
        }

        var numBones = (int)rawNumBones;
        var translationOffset = HeaderSize;
        var quaternionOffset = checked(translationOffset + numBones * 16);
        var matrixOffset = checked(quaternionOffset + numBones * 16);
        var namesOffset = checked(matrixOffset + numBones * 64);
        var parentsOffset = checked(namesOffset + numBones * 4);
        var flipsOffset = checked(parentsOffset + numBones * 4);
        var flipIndicesOffset = checked(flipsOffset + numBones * 4);
        var flagsOffset = checked(flipIndicesOffset + numBones * 4);
        var expectedLength = checked((flagsOffset + numBones + 3) & ~3);

        if (reader.U32(0x10) != namesOffset ||
            reader.U32(0x14) != parentsOffset ||
            reader.U32(0x18) != flipsOffset ||
            reader.U32(0x1C) != flipIndicesOffset ||
            reader.U32(0x20) != flagsOffset ||
            reader.U32(0x24) != matrixOffset ||
            reader.U32(0x28) != translationOffset ||
            reader.U32(0x2C) != quaternionOffset ||
            data.Length != expectedLength)
        {
            return false;
        }

        var names = new uint[numBones];
        var parents = new uint[numBones];
        var nameToIndex = new Dictionary<uint, int>(numBones);
        var inverseBinds = new Matrix4x4[numBones];
        for (var index = 0; index < numBones; index++)
        {
            var name = reader.U32(namesOffset + index * 4);
            if (name == 0 || !nameToIndex.TryAdd(name, index))
            {
                return false;
            }

            names[index] = name;
            parents[index] = reader.U32(parentsOffset + index * 4);

            var tx = reader.F32(translationOffset + index * 16);
            var ty = reader.F32(translationOffset + index * 16 + 4);
            var tz = reader.F32(translationOffset + index * 16 + 8);
            var tw = reader.F32(translationOffset + index * 16 + 12);
            if (!IsFinite(tx, ty, tz, tw) ||
                reader.U32(translationOffset + index * 16 + 12) != 0x3F800000)
            {
                return false;
            }

            var qx = reader.F32(quaternionOffset + index * 16);
            var qy = reader.F32(quaternionOffset + index * 16 + 4);
            var qz = reader.F32(quaternionOffset + index * 16 + 8);
            var qw = reader.F32(quaternionOffset + index * 16 + 12);
            if (!IsFinite(qx, qy, qz, qw))
            {
                return false;
            }

            var inverseBindOffset = matrixOffset + index * 64;
            var inverseBind = ReadMatrix(reader, inverseBindOffset);
            if (!IsFinite(inverseBind) ||
                reader.U32(inverseBindOffset + 12) != 0 ||
                reader.U32(inverseBindOffset + 28) != 0 ||
                reader.U32(inverseBindOffset + 44) != 0 ||
                reader.U32(inverseBindOffset + 60) != 0x3F800000 ||
                !Matrix4x4.Invert(inverseBind, out _))
            {
                return false;
            }

            inverseBinds[index] = inverseBind;
        }

        for (var index = 0; index < numBones; index++)
        {
            var parent = parents[index];
            var parentIndex = -1;
            if (parent != 0 &&
                (!nameToIndex.TryGetValue(parent, out parentIndex) || parentIndex >= index))
            {
                return false;
            }

            var flip = reader.U32(flipsOffset + index * 4);
            var flipIndex = reader.U32(flipIndicesOffset + index * 4);
            if (flip == 0)
            {
                if (flipIndex != uint.MaxValue)
                {
                    return false;
                }
            }
            else if (!nameToIndex.TryGetValue(flip, out var resolvedFlipIndex) ||
                     flipIndex != resolvedFlipIndex)
            {
                return false;
            }

            Matrix4x4.Invert(inverseBinds[index], out var world);
            var local = parentIndex >= 0
                ? world * inverseBinds[parentIndex]
                : world;
            var serializedTranslation = new Vector3(
                reader.F32(translationOffset + index * 16),
                reader.F32(translationOffset + index * 16 + 4),
                reader.F32(translationOffset + index * 16 + 8));
            if (!IsFinite(local) ||
                Vector3.Distance(local.Translation, serializedTranslation) > TranslationTolerance)
            {
                return false;
            }
        }

        for (var offset = flagsOffset + numBones; offset < data.Length; offset++)
        {
            if (data[offset] != 0)
            {
                return false;
            }
        }

        for (var index = 0; index < numBones; index++)
        {
            if (!IsKnownBoneFlags(data[flagsOffset + index]))
            {
                return false;
            }
        }

        layout = new Layout(
            numBones,
            namesOffset,
            parentsOffset,
            flipsOffset,
            matrixOffset);
        return true;
    }

    private static Matrix4x4 ReadMatrix(EndianSpanReader reader, int offset)
    {
        return new Matrix4x4(
            reader.F32(offset), reader.F32(offset + 4),
            reader.F32(offset + 8), reader.F32(offset + 12),
            reader.F32(offset + 16), reader.F32(offset + 20),
            reader.F32(offset + 24), reader.F32(offset + 28),
            reader.F32(offset + 32), reader.F32(offset + 36),
            reader.F32(offset + 40), reader.F32(offset + 44),
            reader.F32(offset + 48), reader.F32(offset + 52),
            reader.F32(offset + 56), reader.F32(offset + 60));
    }

    private static bool IsFinite(float x, float y, float z, float w)
    {
        return float.IsFinite(x) && float.IsFinite(y) &&
               float.IsFinite(z) && float.IsFinite(w);
    }

    private static bool IsFinite(Matrix4x4 value)
    {
        return IsFinite(value.M11, value.M12, value.M13, value.M14) &&
               IsFinite(value.M21, value.M22, value.M23, value.M24) &&
               IsFinite(value.M31, value.M32, value.M33, value.M34) &&
               IsFinite(value.M41, value.M42, value.M43, value.M44);
    }

    // The field's semantics remain opaque, but this is the complete value
    // domain across all 56,248 bones in the 735-file P8/PG corpus. Keep it as
    // a discriminator rather than silently accepting arbitrary flag bytes.
    private static bool IsKnownBoneFlags(byte value)
    {
        return value is 0x00 or 0x01 or 0x04 or 0x05 or 0x07 or 0x08 or 0x09 or 0x0A;
    }

    private readonly record struct Layout(
        int NumBones,
        int NamesOffset,
        int ParentsOffset,
        int FlipsOffset,
        int MatrixOffset);
}
