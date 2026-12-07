// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Samples the immutable prepared v6 pulse table at the host's bounded presentation frame.</summary>
internal static class PsxNativeColourPulseShader
{
    internal const string Source = """
        ByteAddressBuffer PulseTable : register(t1);
        float4 SamplePulse(float4 original, uint code, uint frame)
        {
            if (code == 0u) return original;
            // Every source code, count, offset and key was validated before immutable upload.
            uint header = (code - 1u) * 20u;
            uint offset = PulseTable.Load(header);
            uint count = PulseTable.Load(header + 4u);
            uint key = PulseTable.Load(header + 8u);
            uint accumulator = PulseTable.Load(header + 12u);
            uint cycle = PulseTable.Load(header + 16u);
            if (key >= count) key = 0u;
            if (cycle == 0u) return asfloat(PulseTable.Load4(offset + key * 20u));
            uint time = (accumulator + frame) % cycle;
            [loop] for (uint visited = 0u; visited < count; visited++)
            {
                uint interval = PulseTable.Load(offset + key * 20u + 16u);
                // A key that lasts no time is passed through in the same step, as the game's pulse walk does.
                if (time < interval) break;
                time -= interval;
                key = (key + 1u) % count;
            }
            uint interval = PulseTable.Load(offset + key * 20u + 16u);
            float amount = interval == 0u ? 0.0 : (float)time / (float)interval;
            float4 first = asfloat(PulseTable.Load4(offset + key * 20u));
            float4 second = asfloat(PulseTable.Load4(offset + ((key + 1u) % count) * 20u));
            return lerp(first, second, amount);
        }
        """;
}
#endif
