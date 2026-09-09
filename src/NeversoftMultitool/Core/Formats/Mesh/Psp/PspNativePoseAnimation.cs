using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Direct Remix source-key evaluation, before decomposition. The independent-segment
///     float32 clock does not emulate cinematic clock corrections or the optional native
///     preexpanded cache. Ordinary glTF channels remain an explicitly portable fallback.
/// </summary>
internal sealed class PspNativePoseAnimation
{
    internal const string MetadataKey = "neversoftPspNativePose";
    private const int MaximumBones = 1024;
    private const int MaximumKeys = 1_000_000;
    private readonly Track[] _bones;
    private readonly Head? _head;
    private readonly int[] _parents;
    private readonly Track _world;

    private PspNativePoseAnimation(float start, float end, int[] parents, Track[] bones, Track world, Head? head)
    {
        StartTime = start;
        EndTime = end;
        _parents = parents;
        _bones = bones;
        _world = world;
        _head = head;
    }

    internal float StartTime { get; }
    internal float EndTime { get; }
    internal IReadOnlyList<int> Parents => _parents;
    internal int BoneCount => _bones.Length;

    internal static PspNativePoseAnimation Create(SkaAnimation animation, Ps2Skeleton skeleton,
        SkaBoneTrack world, PspCutAnimationCatalog.Segment segment,
        Ps2Skeleton? parentSkeleton, SkaAnimation? parentAnimation)
    {
        if (animation.Version != 1 || animation.Flags is not (0x06919000 or 0x06919100)
                                   || animation.BoneTracks.Length != skeleton.Bones.Length)
        {
            throw Invalid("source profile/rig");
        }

        var bones = animation.BoneTracks.Select(track => Track.FromSource(track, false)).ToArray();
        Head? head = null;
        if (parentSkeleton != null || parentAnimation != null)
        {
            if (parentSkeleton == null || parentAnimation == null
                                       || parentAnimation.Version != 1 ||
                                       parentAnimation.Flags is not (0x06919000 or 0x06919100)
                                       || parentSkeleton.Bones.Length != parentAnimation.BoneTracks.Length)
            {
                throw Invalid("parent source profile/rig");
            }

            var neck = Array.FindIndex(parentSkeleton.Bones, bone => bone.NameChecksum == 0x5A0E0860);
            var dummy = Array.FindIndex(parentSkeleton.Bones, bone => bone.NameChecksum == 0x9F173EEB);
            if (neck < 0)
            {
                throw Invalid("missing parent neck");
            }

            var chain = new List<Track>();
            for (var index = neck; index >= 0; index = parentSkeleton.Bones[index].ParentIndex)
            {
                if (index >= parentAnimation.BoneTracks.Length || chain.Count >= MaximumBones)
                {
                    throw Invalid("parent hierarchy");
                }

                chain.Add(Track.FromSource(parentAnimation.BoneTracks[index], false));
            }

            head = new Head(chain.ToArray(), parentSkeleton.Bones[neck].InverseBindMatrix,
                dummy < 0 ? null : parentSkeleton.Bones[dummy].InverseBindMatrix);
        }

        var result = new PspNativePoseAnimation(segment.StartTime, segment.EndTime,
            skeleton.Bones.Select(bone => bone.ParentIndex).ToArray(), bones, Track.FromSource(world, true), head);
        // Export and external consumers share the same bounded contract. Do not
        // silently drop native data when an authenticated source loses provenance.
        return FromJson(result.ToJson(Enumerable.Range(0, bones.Length).ToArray()), bones.Length, out _);
    }

    internal JsonObject ToJson(IReadOnlyList<int> nodes)
    {
        if (nodes.Count != BoneCount)
        {
            throw Invalid("node mapping length");
        }

        var json = new JsonObject
        {
            ["version"] = 1,
            ["clock"] = "remix_segment_float32",
            ["startTime"] = StartTime,
            ["endTime"] = EndTime,
            ["nodes"] = Integers(nodes),
            ["parents"] = Integers(_parents),
            ["bones"] = new JsonArray(_bones.Select(track => (JsonNode)track.ToJson()).ToArray()),
            ["world"] = _world.ToJson()
        };
        if (_head is { } head)
        {
            var value = new JsonObject
            {
                ["chain"] = new JsonArray(head.Chain.Select(track => (JsonNode)track.ToJson()).ToArray()),
                ["inverseNeck"] = Floats(Elements(head.InverseNeck))
            };
            if (head.InverseDummy is { } dummy)
            {
                value["inverseDummy"] = Floats(Elements(dummy));
            }

            json["head"] = value;
        }

        return json;
    }

    internal static PspNativePoseAnimation FromJson(JsonNode? json, int nodeCount, out int[] nodes)
    {
        try
        {
            if (json is not JsonObject value || value["version"]?.GetValue<int>() != 1
                                             || value["clock"]?.GetValue<string>() != "remix_segment_float32" ||
                                             nodeCount <= 0)
            {
                throw Invalid("version/clock");
            }

            var start = Number(value["startTime"]);
            var end = Number(value["endTime"]);
            // Packet ticks are signed integers, but the independent camera
            // window is float seconds and can continue holding their last key.
            if (start < 0 || end <= start || !float.IsFinite(Mul(end, 60)))
            {
                throw Invalid("segment range");
            }

            nodes = ReadIntegers(value["nodes"], 1, MaximumBones);
            if (nodes.Any(index => index < 0 || index >= nodeCount) || nodes.Distinct().Count() != nodes.Length)
            {
                throw Invalid("node mapping");
            }

            var parents = ReadIntegers(value["parents"], nodes.Length, nodes.Length);
            for (var i = 0; i < parents.Length; i++)
            {
                if (i == 0 ? parents[i] != -1 : parents[i] < 0 || parents[i] >= parents.Length || parents[i] == i)
                {
                    throw Invalid("single root topology");
                }

                var parent = i;
                for (var depth = 0; parent >= 0; depth++, parent = parents[parent])
                {
                    if (depth >= parents.Length)
                    {
                        throw Invalid("parent cycle");
                    }
                }
            }

            var budget = MaximumKeys;
            var bones = ReadTracks(value["bones"], nodes.Length, nodes.Length, ref budget);
            var world = ReadTrack(value["world"], true, ref budget);
            Head? head = null;
            if (value["head"] is { } h)
            {
                if (h is not JsonObject)
                {
                    throw Invalid("head");
                }

                head = new Head(ReadTracks(h["chain"], 1, MaximumBones, ref budget),
                    ReadMatrix(h["inverseNeck"]), h["inverseDummy"] is { } d ? ReadMatrix(d) : null);
            }

            return new PspNativePoseAnimation(start, end, parents, bones, world, head);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException
                                       or ArgumentException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("Invalid PSP native pose JSON.", ex);
        }
    }

    internal Matrix4x4[] Evaluate(double localTime)
    {
        if (!double.IsFinite(localTime))
        {
            throw Invalid("local time");
        }

        var local = Math.Clamp(localTime, 0, Sub(EndTime, StartTime));
        var global = Math.Clamp((float)(StartTime + local), StartTime, EndTime);
        var tick = Mul(global, 60);
        var matrices = _bones.Select(track => track.Matrix(tick)).ToArray();
        var world = _world.Matrix(tick);
        if (_head is { } head)
        {
            var neck = Matrix4x4.Identity;
            foreach (var track in head.Chain)
            {
                neck *= track.Matrix(tick);
            }

            neck = PspCutSkeletonFile.InvertUniform(head.InverseNeck) * (head.InverseNeck * neck);
            if (head.InverseDummy is { } dummy)
            {
                var translation = neck.Translation;
                neck.Translation = Vector3.Zero;
                neck = dummy * neck;
                neck.Translation = translation;
            }

            world = neck * world;
        }

        matrices[0] *= world;
        if (matrices.Any(matrix => Elements(matrix).Any(component => !float.IsFinite(component))))
        {
            throw Invalid("nonfinite evaluated matrix");
        }

        return matrices;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Sub(float left, float right)
    {
        return left - right;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Mul(float a, float b)
    {
        return a * b;
    }

    private static Track[] ReadTracks(JsonNode? node, int min, int max, ref int budget)
    {
        if (node is not JsonArray array || array.Count < min || array.Count > max)
        {
            throw Invalid("track count");
        }

        var tracks = new Track[array.Count];
        for (var i = 0; i < tracks.Length; i++)
        {
            tracks[i] = ReadTrack(array[i], false, ref budget);
        }

        return tracks;
    }

    private static Track ReadTrack(JsonNode? node, bool floats, ref int budget)
    {
        if (node is not JsonObject ||
            node["profile"]?.GetValue<string>() != (floats ? "float_components" : "compressed"))
        {
            throw Invalid("track profile");
        }

        var qt = ReadTicks(node["qTicks"], floats ? 1 : 0, 16383, ref budget);
        var tt = ReadTicks(node["tTicks"], 1, 32767, ref budget);
        var q = ReadFloats(node["q"], qt.Length * 4);
        var t = ReadFloats(node["t"], tt.Length * 3);
        var rotations = Enumerable.Range(0, qt.Length)
            .Select(i => new Quaternion(q[4 * i], q[4 * i + 1], q[4 * i + 2], q[4 * i + 3])).ToArray();
        if (rotations.Any(value => value == default))
        {
            throw Invalid("zero quaternion");
        }

        return new Track(floats, qt, rotations, tt,
            Enumerable.Range(0, tt.Length).Select(i => new Vector3(t[3 * i], t[3 * i + 1], t[3 * i + 2])).ToArray());
    }

    private static int[] ReadTicks(JsonNode? node, int min, int maximum, ref int budget)
    {
        var ticks = ReadIntegers(node, min, Math.Min(budget, MaximumKeys));
        budget -= ticks.Length;
        for (var i = 0; i < ticks.Length; i++)
        {
            if (ticks[i] < 0 || ticks[i] > maximum || (i > 0 && ticks[i] <= ticks[i - 1]))
            {
                throw Invalid("tick range/order");
            }
        }

        return ticks;
    }

    private static int[] ReadIntegers(JsonNode? node, int min, int max)
    {
        if (node is not JsonArray array || array.Count < min || array.Count > max)
        {
            throw Invalid("integer array length");
        }

        return array.Select(value => value?.GetValue<int>() ?? throw Invalid("integer")).ToArray();
    }

    private static float Number(JsonNode? node)
    {
        var value = node?.GetValue<float>() ?? throw Invalid("float");
        return float.IsFinite(value) ? value : throw Invalid("nonfinite float");
    }

    private static float[] ReadFloats(JsonNode? node, int count)
    {
        if (node is not JsonArray array || array.Count != count)
        {
            throw Invalid("float array length");
        }

        return array.Select(Number).ToArray();
    }

    private static Matrix4x4 ReadMatrix(JsonNode? node)
    {
        var v = ReadFloats(node, 16);
        if (Math.Abs(v[3]) > 1e-6f || Math.Abs(v[7]) > 1e-6f || Math.Abs(v[11]) > 1e-6f || Math.Abs(v[15] - 1) > 1e-6f)
        {
            throw Invalid("affine matrix");
        }

        return new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13],
            v[14], v[15]);
    }

    private static float[] Elements(Matrix4x4 m)
    {
        return
        [
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
        ];
    }

    private static JsonArray Integers(IEnumerable<int> values)
    {
        return new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static JsonArray Floats(IEnumerable<float> values)
    {
        return new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("Invalid PSP native pose: " + message);
    }

    private sealed record Head(Track[] Chain, Matrix4x4 InverseNeck, Matrix4x4? InverseDummy);

    private sealed record Track(bool FloatComponents, int[] QTicks, Quaternion[] Q, int[] TranslationTicks, Vector3[] T)
    {
        internal static Track FromSource(SkaBoneTrack source, bool floats)
        {
            if (source.SourceRotationTicks is not { } qt || source.SourceTranslationTicks is not { } tt
                                                         || source.SourceRotationWNegative is not { } signs ||
                                                         source.SourceRotationComponents is not { } xyz
                                                         || qt.Length != source.RotationKeys.Length ||
                                                         tt.Length != source.TranslationKeys.Length
                                                         || signs.Length != qt.Length || xyz.Length != qt.Length)
            {
                throw Invalid("missing source-key provenance");
            }

            var quaternions = new Quaternion[qt.Length];
            for (var i = 0; i < qt.Length; i++)
            {
                var v = xyz[i];
                if (!floats && v == Vector3.Zero)
                {
                    quaternions[i] = Quaternion.Identity;
                }
                else
                {
                    // Native 16B00/15B10 association, not 1-(x*x+y*y+z*z).
                    var w = MathF.Sqrt(Math.Max(0, Sub(Sub(Sub(1, Mul(v.X, v.X)), Mul(v.Y, v.Y)), Mul(v.Z, v.Z))));
                    quaternions[i] = new Quaternion(-v.X, -v.Y, -v.Z, signs[i] ? -w : w);
                }
            }

            return new Track(floats, (int[])qt.Clone(), quaternions, (int[])tt.Clone(),
                source.TranslationKeys.Select(key => key.Translation).ToArray());
        }

        internal JsonObject ToJson()
        {
            return new JsonObject
            {
                ["profile"] = FloatComponents ? "float_components" : "compressed",
                ["qTicks"] = Integers(QTicks),
                ["tTicks"] = Integers(TranslationTicks),
                ["q"] = Floats(Q.SelectMany(q => new[] { q.X, q.Y, q.Z, q.W })),
                ["t"] = Floats(T.SelectMany(t => new[] { t.X, t.Y, t.Z }))
            };
        }

        // Keep the native scalar sub/mul/add boundaries, including on FMA-capable CPUs.
        private static float Lerp(float a, float b, float u)
        {
            return Add(a, Mul(Sub(b, a), u));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float Add(float a, float b)
        {
            return a + b;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float Div(float a, float b)
        {
            return a / b;
        }

        private static (int A, int B, float U) Bracket(int[] ticks, float time, bool firstBefore)
        {
            if (time < ticks[0])
            {
                var index = firstBefore ? 0 : ticks.Length - 1;
                return (index, index, 0);
            }

            if (ticks.Length == 1 || time > ticks[^1])
            {
                return (ticks.Length - 1, ticks.Length - 1, 0);
            }

            var low = 1;
            var high = ticks.Length - 1;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (ticks[middle] < time)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return (low - 1, low, Div(Sub(time, ticks[low - 1]), Sub(ticks[low], ticks[low - 1])));
        }

        private static Quaternion Nlerp(Quaternion a, Quaternion b, float u)
        {
            var dot = Add(Add(Add(Mul(a.X, b.X), Mul(a.Y, b.Y)), Mul(a.Z, b.Z)), Mul(a.W, b.W));
            if (dot < 0)
            {
                b = Quaternion.Negate(b);
            }

            var q = new Quaternion(Lerp(a.X, b.X, u), Lerp(a.Y, b.Y, u), Lerp(a.Z, b.Z, u), Lerp(a.W, b.W, u));
            var squared = Add(Add(Add(Mul(q.X, q.X), Mul(q.Y, q.Y)), Mul(q.Z, q.Z)), Mul(q.W, q.W));
            var inverse = Div(1, MathF.Sqrt(squared));
            return new Quaternion(Mul(q.X, inverse), Mul(q.Y, inverse), Mul(q.Z, inverse), Mul(q.W, inverse));
        }

        internal Matrix4x4 Matrix(float tick)
        {
            var q = Quaternion.Identity;
            if (Q.Length > 0)
            {
                var (a, b, u) = Bracket(QTicks, tick, false);
                q = u switch
                {
                    0f => Q[a],
                    1f => Q[b],
                    _ => Nlerp(Q[a], Q[b], u)
                };
            }

            var (ta, tb, tu) = Bracket(TranslationTicks, tick, !FloatComponents);
            var t = tu switch
            {
                0f => T[ta],
                1f => T[tb],
                _ => new Vector3(
                    Lerp(T[ta].X, T[tb].X, tu), Lerp(T[ta].Y, T[tb].Y, tu), Lerp(T[ta].Z, T[tb].Z, tu))
            };
            var matrix = Matrix4x4.CreateFromQuaternion(q); // Intentionally not normalized.
            matrix.Translation = t;
            return matrix;
        }
    }
}
