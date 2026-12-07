using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Re-derives the viewer's own work from an exported GLB â€” bucket vertices by
///     normalized <c>COLOR_1.W</c> lane, look the channel up in the scene-level
///     table, evaluate it at frame 0 â€” and checks the result against the colour
///     actually stored on the vertex.
///     <para>
///         This deliberately reads the GLB rather than the in-memory document, so
///         it exercises the encoding, the scene extras and the lane packing the way
///         a consumer would.
///     </para>
/// </summary>
internal static class PsxColourPulseGlbInspector
{
    private const float FrameZeroTolerance = 1f / 255f + 1e-3f;

    /// <summary>
    ///     A corner without a PS1 packet (v6) is drawn with a continuous lerp in
    ///     the display domain, but its stored colour is a whole byte of the
    ///     display-domain colour table, linearized. So frame 0 must match it
    ///     within one byte of the display domain (<see cref="Comparable" />),
    ///     plus float noise and the bake's integer weight, as
    ///     PsxColourPulseChannels requires.
    /// </summary>
    private const float PortableFrameZeroTolerance = 1f / 255f + 1e-3f;

    /// <summary>Returns the number of pulsed vertices checked.</summary>
    public static int CheckFrameZero(byte[] glb, out List<string> mismatches)
    {
        mismatches = [];
        var (json, binary) = SplitGlb(glb);
        using var document = json;
        var root = document.RootElement;

        var sceneIndex = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
        if (!root.TryGetProperty("scenes", out var scenes) || scenes.GetArrayLength() <= sceneIndex)
        {
            return 0;
        }

        if (!scenes[sceneIndex].TryGetProperty("extras", out var extras)
            || !extras.TryGetProperty("neversoftColourPulseChannels", out var channelsJson))
        {
            return 0;
        }

        var channels = channelsJson.EnumerateArray().ToArray();
        var checkedVertices = 0;

        foreach (var primitive in root.GetProperty("meshes").EnumerateArray()
                     .SelectMany(mesh => mesh.GetProperty("primitives").EnumerateArray()))
        {
            var attributes = primitive.GetProperty("attributes");
            if (!attributes.TryGetProperty("COLOR_1", out var flagsIndex)
                || !attributes.TryGetProperty("_PSX_COLOR_0", out var colorIndex))
            {
                continue;
            }

            var flags = ReadAccessor(root, binary, flagsIndex.GetInt32());
            var colors = ReadAccessor(root, binary, colorIndex.GetInt32());

            for (var i = 0; i < flags.Count && i < colors.Count; i++)
            {
                var channel = PsxColourPulseLane.DecodeIndex(flags[i][3]);
                if (channel < 0)
                {
                    continue;
                }

                if (channel >= channels.Length)
                {
                    mismatches.Add($"vertex {i}: channel {channel} is outside the {channels.Length}-entry table");
                    continue;
                }

                // COLOR_1.Z marks the packet as valid. A corner without one
                // (v6) is drawn with the display-domain lerp, not the byte
                // rounding, and its channel must say so.
                var hasPacket = flags[i][2] >= 0.5f;
                if (!hasPacket && !IsDisplayInterpolated(channels[channel]))
                {
                    mismatches.Add($"channel {channel} vertex {i}: a corner without a packet is bound to a " +
                                   "channel that is not marked portableDisplayInterpolation");
                    continue;
                }

                var expected = hasPacket
                    ? EvaluateFrameZero(channels[channel])
                    : EvaluatePortableFrameZero(channels[channel]);
                var tolerance = hasPacket ? FrameZeroTolerance : PortableFrameZeroTolerance;
                var actual = colors[i];
                for (var c = 0; c < 4; c++)
                {
                    // The bake rounds in the 0..255 byte domain with the
                    // engine's GTE arithmetic; a consumer applies the same
                    // rounding to the normalized packet keys, which is exact
                    // for byte-aligned keys and within one byte for transformed
                    // ones (a quarter-rate additive alpha). One byte plus float
                    // noise; a genuinely mis-bound channel is out by 0.1-0.7.
                    // Without a packet the one byte is a display-domain byte.
                    if (Math.Abs(Comparable(expected[c], c, hasPacket) - Comparable(actual[c], c, hasPacket))
                        <= tolerance)
                    {
                        continue;
                    }

                    mismatches.Add(
                        $"channel {channel} vertex {i}: stored [{string.Join(", ", actual.Select(v => v.ToString("F4")))}] " +
                        $"but frame 0 is [{string.Join(", ", expected.Select(v => v.ToString("F4")))}]");
                    break;
                }

                checkedVertices++;
            }
        }

        return checkedVertices;
    }

    /// <summary>
    ///     The viewer's frame zero: the engine's key walk (a zero-interval key is
    ///     passed through) and its integer weight and byte rounding applied to the
    ///     packet keys.
    /// </summary>
    private static float[] EvaluateFrameZero(JsonElement channel)
    {
        var (keys, playhead) = LocateFrameZero(channel, "keys");
        var current = keys[playhead.KeyIndex];
        var next = keys[playhead.NextKeyIndex];
        var result = new float[4];
        for (var c = 0; c < 4; c++)
        {
            result[c] = PsxColourPulseEvaluator.InterpolateNormalized(current[c], next[c], playhead.Weight);
        }

        return result;
    }

    /// <summary>
    ///     Frame zero of a corner without a PS1 packet (v6), as the viewer draws
    ///     its <c>COLOR_0</c>: the engine's key walk, then each portable key
    ///     encoded back to its display colour, the continuous lerp of
    ///     <c>Time / Interval</c> there, and the sRGB decode of the result. Alpha
    ///     is lerped as it is. A held pulse shows its current key.
    /// </summary>
    private static float[] EvaluatePortableFrameZero(JsonElement channel)
    {
        var (keys, playhead) = LocateFrameZero(channel, "portableKeys");
        var fraction = playhead.Interval == 0 ? 0f : playhead.Time / (float)playhead.Interval;
        var current = keys[playhead.KeyIndex];
        var next = keys[playhead.NextKeyIndex];
        var result = new float[4];
        for (var c = 0; c < 3; c++)
        {
            var from = ToDisplay(current[c]);
            result[c] = ToLinear(from + (ToDisplay(next[c]) - from) * fraction);
        }

        result[3] = current[3] + (next[3] - current[3]) * fraction;
        return result;
    }

    /// <summary>Whether the writer marked the channel for display-domain interpolation.</summary>
    private static bool IsDisplayInterpolated(JsonElement channel)
    {
        return channel.TryGetProperty("portableDisplayInterpolation", out var flag)
               && flag.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    ///     One component as the frame-zero check compares it: a packet value and
    ///     any alpha as stored, a v6 colour component back in the display domain
    ///     its byte came from (the sRGB encode).
    /// </summary>
    private static float Comparable(float value, int component, bool hasPacket)
    {
        if (hasPacket || component == 3)
        {
            return value;
        }

        return ToDisplay(value);
    }

    /// <summary>The sRGB encode.</summary>
    private static float ToDisplay(float value)
    {
        value = Math.Max(value, 0f);
        return value <= 0.0031308f
            ? value * 12.92f
            : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }

    /// <summary>The sRGB decode the writer linearizes a v6 colour with.</summary>
    private static float ToLinear(float value)
    {
        value = Math.Max(value, 0f);
        return value <= 0.04045f
            ? value / 12.92f
            : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }

    /// <summary>Reads one of a channel's key tables and walks it to the serialized playhead.</summary>
    private static (float[][] Keys, PsxColourPulsePlayhead Playhead) LocateFrameZero(
        JsonElement channel,
        string keyProperty)
    {
        var keys = channel.GetProperty(keyProperty).EnumerateArray()
            .Select(static key => key.EnumerateArray().Select(static v => v.GetSingle()).ToArray())
            .ToArray();
        var intervals = channel.GetProperty("intervals").EnumerateArray()
            .Select(static v => (byte)v.GetSingle())
            .ToArray();

        var keyIndex = (int)channel.GetProperty("keyIndex").GetSingle();
        var time = (int)channel.GetProperty("accumulator").GetSingle();
        return (keys, PsxColourPulseEvaluator.Locate(intervals, keyIndex, time));
    }

    private static (JsonDocument Json, byte[] Binary) SplitGlb(byte[] glb)
    {
        JsonDocument? json = null;
        byte[] binary = [];
        var offset = 12;
        while (offset + 8 <= glb.Length)
        {
            var length = BitConverter.ToInt32(glb, offset);
            var type = BitConverter.ToUInt32(glb, offset + 4);
            if (type == 0x4E4F534A)
            {
                json = JsonDocument.Parse(glb.AsMemory(offset + 8, length));
            }
            else
            {
                binary = glb.AsSpan(offset + 8, length).ToArray();
            }

            offset += 8 + length;
        }

        return (json ?? throw new InvalidDataException("No JSON chunk"), binary);
    }

    private static List<float[]> ReadAccessor(JsonElement root, byte[] binary, int accessorIndex)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];

        var componentCount = accessor.GetProperty("type").GetString() switch
        {
            "VEC4" => 4,
            "VEC3" => 3,
            "VEC2" => 2,
            _ => 1
        };
        var componentType = accessor.GetProperty("componentType").GetInt32();
        var componentSize = componentType switch
        {
            5126 => 4, // FLOAT
            5123 => 2, // UNSIGNED_SHORT
            5121 => 1, // UNSIGNED_BYTE
            _ => 4
        };
        var normalized = accessor.TryGetProperty("normalized", out var n) && n.GetBoolean();

        var baseOffset = (view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0)
                         + (accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : componentCount * componentSize;

        var count = accessor.GetProperty("count").GetInt32();
        var values = new List<float[]>(count);
        for (var i = 0; i < count; i++)
        {
            var element = new float[componentCount];
            for (var c = 0; c < componentCount; c++)
            {
                var at = baseOffset + i * stride + c * componentSize;
                element[c] = componentType switch
                {
                    5126 => BitConverter.ToSingle(binary, at),
                    5123 => normalized ? BitConverter.ToUInt16(binary, at) / 65535f : BitConverter.ToUInt16(binary, at),
                    5121 => normalized ? binary[at] / 255f : binary[at],
                    _ => 0f
                };
            }

            values.Add(element);
        }

        return values;
    }
}