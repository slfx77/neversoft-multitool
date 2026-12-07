// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
namespace NeversoftMultitool.Rendering;

/// <summary>Samples the immutable prepared v6 pulse table at the host's bounded presentation frame.</summary>
/// <remarks>
/// The keys are linear and are lerped as the display colours they were linearized from, then linearized again, as
/// PsxNativeColourPulse.Sample and every other consumer of a v6 channel do: Spider-Man PC lerps the key bytes before
/// its gamma table (SpideyPC.exe 0x00476790). The helpers carry their own names because this text is compiled ahead
/// of the scene shader, which declares ToDisplay and ToLinear itself.
/// </remarks>
internal static class PsxNativeColourPulseShader
{
    internal const string Source = """
        ByteAddressBuffer PulseTable : register(t1);
        // The sRGB encode that undoes the writer's DisplayRgbToLinear.
        float PulseToDisplay(float value)
        {
            value = max(value, 0.0);
            return value <= 0.0031308 ? value * 12.92 : 1.055 * pow(value, 1.0 / 2.4) - 0.055;
        }
        // The writer's DisplayRgbToLinear for one component.
        float PulseToLinear(float value)
        {
            value = max(value, 0.0);
            return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4);
        }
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
            // The game lerps the key bytes, so the lerp runs on the display colours the keys came from.
            float3 firstDisplay = float3(PulseToDisplay(first.r), PulseToDisplay(first.g), PulseToDisplay(first.b));
            float3 secondDisplay = float3(PulseToDisplay(second.r), PulseToDisplay(second.g), PulseToDisplay(second.b));
            float3 mixed = lerp(firstDisplay, secondDisplay, amount);
            return float4(PulseToLinear(mixed.r), PulseToLinear(mixed.g), PulseToLinear(mixed.b),
                lerp(first.a, second.a, amount));
        }
        """;
}
#endif
