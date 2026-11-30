// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Clock-driven texture offsets uploaded to VF27 for an ordinary static WorldZone draw.</summary>
internal sealed record Ps2WorldzoneUvMotion(Vector2 Velocity, Vector2 Frequency, Vector2 Amplitude, Vector2 Phase)
{
    private const int QuarterIntervals = 118;
    private static readonly (float Sin, float Cos)[] QuarterWave = CreateQuarterWave();

    internal static Ps2WorldzoneUvMotion? Read(byte[] data, int section, int nodeOffset, int? dispatch)
    {
        if (dispatch != 72 || nodeOffset < 0 || nodeOffset > data.Length - 0x50 || section < 0)
        {
            return null;
        }
        var node = data.AsSpan(nodeOffset);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(node[0x1C..]);
        // Exclude explicit/scripted offsets, alternate geometry and the environment-map union.
        if ((flags & 0x08014202u) != 0x202u)
        {
            return null;
        }
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(node[0x34..]);
        var start = (long)section + offset;
        if ((offset & 3) != 0 || start > data.Length - 32)
        {
            return null;
        }
        var parameters = data.AsSpan((int)start, 32);
        var velocity = ReadPair(parameters);
        var frequency = ReadPair(parameters[8..]);
        var amplitude = ReadPair(parameters[16..]);
        var phase = ReadPair(parameters[24..]);
        if (!Finite(velocity) || !Finite(frequency) || !Finite(amplitude) || !Finite(phase) ||
            frequency.X < 0 || frequency.Y < 0 || phase.X < 0 || phase.Y < 0)
        {
            return null;
        }
        return new(velocity, frequency, amplitude, phase);
    }

    internal Vector2 Sample(uint milliseconds)
    {
        // SLUS_212.95 001D6BAC reads the unsigned game clock in milliseconds.
        var seconds = milliseconds * 0.001f;
        return new(SampleAxis(seconds, Velocity.X, Frequency.X, Amplitude.X, Phase.X),
            SampleAxis(seconds, Velocity.Y, Frequency.Y, Amplitude.Y, Phase.Y));
    }

    private static float SampleAxis(float seconds, float velocity, float frequency, float amplitude, float phase)
    {
        var angle = frequency * seconds + phase;
        if (!float.IsFinite(angle))
        {
            return 0;
        }
        angle -= MathF.Truncate(angle * (0.5f / MathF.PI)) * MathF.Tau;
        var quadrant = (int)(angle * (2f / MathF.PI));
        var position = (angle - quadrant * (MathF.PI / 2)) * (QuarterIntervals * (2f / MathF.PI));
        var index = Math.Clamp((int)position, 0, QuarterIntervals - 1);
        // Float angle reduction can land just below zero. CVT.W.S still selects entry zero,
        // and the EE multiplies its delta by the original negative fraction at 001D6CF0.
        var fraction = position is > -1f and < 0f ? position : Math.Clamp(position - index, 0f, 1f);
        var start = (quadrant & 1) == 0 ? QuarterWave[index].Sin : QuarterWave[index].Cos;
        var end = (quadrant & 1) == 0 ? QuarterWave[index + 1].Sin : QuarterWave[index + 1].Cos;
        var wave = start + fraction * (end - start);
        if ((quadrant & 2) != 0)
        {
            wave = -wave;
        }
        var shifted = velocity * seconds + amplitude * wave + 8f;
        if (!float.IsFinite(shifted))
        {
            return 0;
        }
        // 001D6E18 and 001D7048 fold the offset over sixteen repeats, then truncate to signed Q4.12.
        var remainder = shifted - 16f * MathF.Floor(MathF.Truncate(shifted) / 16f);
        var wrapped = remainder < 0 ? remainder + 8f : remainder - 8f;
        return unchecked((short)(int)(wrapped * 4096f)) / 4096f;
    }

    private static (float Sin, float Cos)[] CreateQuarterWave()
    {
        // 00110340 samples 119 endpoints across one quadrant. 001D6B50 interpolates adjacent entries.
        var wave = new (float, float)[QuarterIntervals + 1];
        for (var i = 0; i < wave.Length; i++)
        {
            wave[i] = MathF.SinCos(i * (MathF.PI / (2 * QuarterIntervals)));
        }
        return wave;
    }

    private static Vector2 ReadPair(ReadOnlySpan<byte> data) =>
        new(BinaryPrimitives.ReadSingleLittleEndian(data), BinaryPrimitives.ReadSingleLittleEndian(data[4..]));

    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}
