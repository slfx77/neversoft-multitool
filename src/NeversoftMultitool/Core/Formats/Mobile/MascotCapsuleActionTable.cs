using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Observed Mascot Capsule v5 action records, with explicit source-frame evaluation.</summary>
public sealed class MascotCapsuleActionTable
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public required int BoneCount { get; init; }
    public required uint DeclaredDataSize { get; init; }
    public required ushort[] TransformCounts { get; init; }
    public required Action[] Actions { get; init; }
    public required int FooterOffset { get; init; }
    public required byte[] Footer { get; init; }

    public static MascotCapsuleActionTable Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < 50 or > MaximumBytes || !data.StartsWith("MT\u0005\0"u8))
        {
            throw Invalid("Expected a bounded MTRA v5 resource");
        }

        var reader = new Reader(data, token);
        reader.Skip(4);
        var actionCount = reader.U16();
        var boneCount = reader.U16();
        if (actionCount is < 1 or > 256 || boneCount is < 1 or > 256)
        {
            throw Invalid("Action or bone count exceeds the supported profile");
        }

        var counts = new ushort[8];
        for (var i = 0; i < counts.Length; i++)
        {
            counts[i] = reader.U16();
        }

        var declaredSize = reader.U32();
        var actualCounts = new int[8];
        var actions = new Action[actionCount];
        for (var actionId = 0; actionId < actionCount; actionId++)
        {
            var frameCount = reader.U16();
            if (frameCount == 0)
            {
                throw Invalid("Action has no source frames");
            }

            var bones = new Bone[boneCount];
            for (var boneId = 0; boneId < boneCount; boneId++)
            {
                token.ThrowIfCancellationRequested();
                var offset = reader.Position;
                var type = reader.U8();
                if (type > 6)
                {
                    throw Invalid("Unsupported bone action type");
                }

                actualCounts[type]++;
                short[]? affine = null, constant = null;
                short? constantRoll = null;
                Key[]? translation = null, scale = null, axis = null, roll = null;
                switch (type)
                {
                    case 0: affine = reader.Shorts(12); break;
                    case 1: break;
                    case 2:
                        translation = reader.Keys(3, frameCount);
                        scale = reader.Keys(3, frameCount);
                        axis = reader.Keys(3, frameCount);
                        roll = reader.Keys(1, frameCount);
                        break;
                    case 3:
                        constant = reader.Shorts(3);
                        axis = reader.Keys(3, frameCount);
                        constantRoll = reader.I16();
                        break;
                    case 4:
                        axis = reader.Keys(3, frameCount);
                        roll = reader.Keys(1, frameCount);
                        break;
                    case 5: axis = reader.Keys(3, frameCount); break;
                    case 6:
                        translation = reader.Keys(3, frameCount);
                        axis = reader.Keys(3, frameCount);
                        roll = reader.Keys(1, frameCount);
                        break;
                }

                bones[boneId] = new Bone(offset, type, affine, constant, constantRoll, translation, scale, axis, roll);
            }

            var dynamicCount = reader.U16();
            reader.Require(checked(dynamicCount * 6));
            var dynamic = new PatternKey[dynamicCount];
            var previous = -1;
            for (var index = 0; index < dynamic.Length; index++)
            {
                var frame = reader.U16();
                var mask = reader.U32();
                if (frame <= previous || frame > frameCount)
                {
                    throw Invalid("Pattern frames are unordered or outside the action");
                }

                dynamic[index] = new PatternKey(frame, mask);
                previous = frame;
            }

            actions[actionId] = new Action(frameCount, bones, dynamic);
        }

        if (!counts.Select(value => (int)value).SequenceEqual(actualCounts))
        {
            throw Invalid("Declared transform counts disagree with the action records");
        }

        if (data.Length - reader.Position != 20)
        {
            throw Invalid("Action records must end at the twenty-byte opaque footer");
        }

        return new MascotCapsuleActionTable
        {
            BoneCount = boneCount,
            DeclaredDataSize = declaredSize,
            TransformCounts = counts,
            Actions = actions,
            FooterOffset = reader.Position,
            Footer = data[reader.Position..].ToArray()
        };
    }

    /// <summary>Returns System.Numerics row-vector matrices. A source frame is not seconds.</summary>
    public Matrix4x4[] Evaluate(int actionIndex, double frame)
    {
        if ((uint)actionIndex >= Actions.Length || !double.IsFinite(frame) || frame < 0 ||
            frame > Actions[actionIndex].FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(frame),
                "Select an action and source frame within its inclusive range.");
        }

        return Actions[actionIndex].Bones.Select(bone => EvaluateBone(bone, frame)).ToArray();
    }

    public uint PatternAt(int actionIndex, double frame, uint initialMask = 0)
    {
        if ((uint)actionIndex >= Actions.Length || !double.IsFinite(frame) || frame < 0 ||
            frame > Actions[actionIndex].FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        foreach (var key in Actions[actionIndex].DynamicPatterns)
        {
            if (key.Frame > Math.Floor(frame))
            {
                break;
            }

            initialMask = key.Mask;
        }

        return initialMask;
    }

    private static Matrix4x4 EvaluateBone(Bone bone, double frame)
    {
        if (bone.Type == 0)
        {
            var m = bone.AffineRaw!;
            return new Matrix4x4(m[0] / 4096f, m[4] / 4096f, m[8] / 4096f, 0,
                m[1] / 4096f, m[5] / 4096f, m[9] / 4096f, 0,
                m[2] / 4096f, m[6] / 4096f, m[10] / 4096f, 0, m[3], m[7], m[11], 1);
        }

        if (bone.Type == 1)
        {
            return Matrix4x4.Identity;
        }

        var direction = Interpolate(bone.RotationAxis!, frame);
        Matrix4x4 rotation;
        if (direction.X.Equals(0f) && direction.Y.Equals(0f))
        {
            rotation = direction.Z < 0 ? Matrix4x4.CreateScale(1, -1, -1) : Matrix4x4.Identity;
        }
        else
        {
            // Acos(normalized Z) loses a small authored tilt when float32
            // rounds Z toward one. Atan2 retains the transverse component.
            var angle = (float)Math.Atan2(
                Math.Sqrt((double)direction.X * direction.X + (double)direction.Y * direction.Y), direction.Z);
            direction = Vector3.Normalize(direction);
            var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, direction));
            rotation = Matrix4x4.CreateFromAxisAngle(axis, angle);
        }

        var roll = bone.Roll != null ? Interpolate(bone.Roll, frame).X : bone.RollConstant ?? 0;
        rotation = Matrix4x4.CreateRotationZ(roll * (MathF.PI / 2048)) * rotation;
        if (bone.Scale != null)
        {
            rotation = Matrix4x4.CreateScale(Interpolate(bone.Scale, frame) / 4096) * rotation;
        }

        var translation = bone switch
        {
            { Translation: { } keys } => Interpolate(keys, frame),
            { TranslationConstant: { } constant } => new Vector3(constant[0], constant[1], constant[2]),
            _ => Vector3.Zero
        };
        rotation.Translation = translation;
        return rotation;
    }

    private static Vector3 Interpolate(Key[] keys, double frame)
    {
        static Vector3 Value(Key key)
        {
            return new Vector3(key.Values[0], key.Values.Length > 1 ? key.Values[1] : 0,
                key.Values.Length > 2 ? key.Values[2] : 0);
        }

        if (frame >= keys[^1].Frame)
        {
            return Value(keys[^1]);
        }

        var low = 0;
        var high = keys.Length - 1;
        while (low + 1 < high)
        {
            var middle = (low + high) / 2;
            if (keys[middle].Frame <= frame)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        var first = keys[low];
        var last = keys[high];
        return Vector3.Lerp(Value(first), Value(last), (float)((frame - first.Frame) / (last.Frame - first.Frame)));
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("MTRA: " + message + ".");
    }

    public sealed record Key(int Frame, short[] Values);

    public sealed record PatternKey(int Frame, uint Mask);

    public sealed record Bone(
        int Offset,
        byte Type,
        short[]? AffineRaw,
        short[]? TranslationConstant,
        short? RollConstant,
        Key[]? Translation,
        Key[]? Scale,
        Key[]? RotationAxis,
        Key[]? Roll);

    public sealed record Action(int FrameCount, Bone[] Bones, PatternKey[] DynamicPatterns);

    private ref struct Reader(ReadOnlySpan<byte> data, CancellationToken token)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _keys;
        public int Position { get; private set; }

        public void Require(int count)
        {
            token.ThrowIfCancellationRequested();
            // All typed fields must end before the retained footer.
            if (count < 0 || count > _data.Length - 20 - Position)
            {
                throw Invalid("Truncated action field");
            }
        }

        public void Skip(int count)
        {
            Require(count);
            Position += count;
        }

        public byte U8()
        {
            Require(1);
            return _data[Position++];
        }

        public ushort U16()
        {
            Require(2);
            var value = BinaryPrimitives.ReadUInt16LittleEndian(_data[Position..]);
            Position += 2;
            return value;
        }

        public short I16()
        {
            return unchecked((short)U16());
        }

        public uint U32()
        {
            Require(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_data[Position..]);
            Position += 4;
            return value;
        }

        public short[] Shorts(int count)
        {
            Require(checked(count * 2));
            var values = new short[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = I16();
            }

            return values;
        }

        public Key[] Keys(int components, int lastFrame)
        {
            var count = U16();
            if (count == 0 || (_keys += count) > 1_000_000)
            {
                throw Invalid("Empty animation track or key budget exceeded");
            }

            Require(checked(count * (components + 1) * 2));
            var keys = new Key[count];
            var previous = -1;
            for (var i = 0; i < count; i++)
            {
                var frame = U16();
                if (frame <= previous || frame > lastFrame || (i == 0 && frame != 0))
                {
                    throw Invalid("Track keys must start at zero and increase within the inclusive action range");
                }

                keys[i] = new Key(frame, Shorts(components));
                previous = frame;
            }

            return keys;
        }
    }
}
