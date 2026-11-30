// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Enabled main-scene fog from the same steady time-of-day state as the level colour.</summary>
internal sealed record Ps2WorldzoneFog(uint Rgb, float Distance, float EffectiveAlpha)
{
    internal static Ps2WorldzoneFog? Read(Thps3ProQb.Value state)
    {
        try
        {
            return ReadFields(state);
        }
        catch (InvalidDataException)
        {
            // An ambiguous optional fog field does not invalidate the independently read level colour.
            return null;
        }
    }

    private static Ps2WorldzoneFog? ReadFields(Thps3ProQb.Value state)
    {
        if (state.Field("fog_on") is not { Kind: QbTokenType.Integer, Integer: 1 } ||
            state.Field("fog_dist") is not { Kind: QbTokenType.Integer, Integer: > 0 } distance ||
            !Channel("fog_alpha", out var alpha) || !Channel("fog_red", out var red) ||
            !Channel("fog_green", out var green) || !Channel("fog_blue", out var blue))
        {
            return null;
        }
        // Retail EE 1A6BC4–1A6C3C and 1E2FFC–1E30B8.
        return new Ps2WorldzoneFog(red | green << 8 | blue << 16, distance.Integer,
            Math.Clamp(alpha / 128f, .003f, .997f));

        bool Channel(string key, out uint result)
        {
            result = 0;
            if (state.Field(key) is not { Kind: QbTokenType.Integer, Integer: >= 0 and <= 255 } field)
            {
                return false;
            }
            result = (uint)field.Integer;
            return true;
        }
    }

    /// <summary>Retail VU1 358–395 and 424–467 pack the fog component into GIF XYZF bits 4..11.</summary>
    internal byte VertexFactor(float eyeDepth, uint sourceFlags)
    {
        // Behind the eye, min(W, near) is W and its ratio contributes the entire alpha.
        var contribution = eyeDepth <= 0 ? EffectiveAlpha :
            MathF.Min(EffectiveAlpha * eyeDepth, Distance) * (1f / eyeDepth);
        var packed = (BitConverter.UInt32BitsToSingle(0x45000FFF) - EffectiveAlpha) + contribution;
        return (byte)((BitConverter.SingleToUInt32Bits(packed) | sourceFlags) >> 4);
    }
}
