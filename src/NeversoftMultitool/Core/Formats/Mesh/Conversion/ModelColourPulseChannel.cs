using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     One animated colour ramp, already transformed into the domains the
///     consumers write into.
///     <para>
///         A PS1 colour pulse animates a PALETTE ENTRY, but the exported colour of
///         a vertex is not the palette colour — it passes through
///         <c>ResolvePaletteColor</c>, <c>ApplyPsxUntexturedBlend</c>,
///         <c>ToPsxPacketColor</c> and <c>DisplayRgbToLinear</c>, in three
///         different output domains. For untextured additive and subtractive
///         faces the PORTABLE keys even move the animation out of RGB and into
///         alpha; their packet keys keep the pulse's RGB with the ABR rate's
///         blend weight as alpha (<see cref="PsxUntexturedBlendCarrier" />), as
///         the static viewer packet does. So rather than
///         publishing raw palette keys and asking every consumer to re-derive
///         that chain, the exporter runs each endpoint through the same helpers
///         the static bake uses and publishes the result. Consumers then lerp in
///         their chosen output domain.
///     </para>
///     <para>
///         Packet keys preserve the native byte-domain interpolation and are
///         validated against the emitted PS1 packet at frame zero. Portable
///         keys are transformed endpoints in linear output space. A PS1 channel
///         lerps them there, so a mid-interval playhead need not equal a static
///         bake that interpolated bytes before a nonlinear display-to-linear
///         transform; direct Blender export therefore keeps its authored
///         <c>Color</c> at frame 1. A channel without a packet (v6) is lerped in
///         the display domain instead (<see cref="PortableDisplayInterpolation" />),
///         as the game does.
///     </para>
/// </summary>
/// <param name="PacketKeys">
///     Keys in the <c>_PSX_COLOR_0</c> domain: raw PS1 packet RGB; an untextured semi-transparent corner carries
///     its ABR blend weight as alpha (<see cref="PsxUntexturedBlendCarrier" />).
/// </param>
/// <param name="PortableKeys">Keys in the <c>COLOR_0</c> (linear glTF) domain.</param>
/// <param name="Intervals">Frames to hold each key before reaching the next, parallel to the key arrays.</param>
/// <param name="InitialKeyIndex">The serialized pre-tick key index.</param>
/// <param name="InitialAccumulator">The serialized pre-tick time accumulator, in frames.</param>
/// <param name="PortableDisplayInterpolation">
///     Whether every consumer lerps <paramref name="PortableKeys" /> in the display domain
///     (<see cref="InterpolatePortable" />). Set for a channel without a PS1 packet (v6): Spider-Man PC
///     interpolates the pulse's key bytes and only then passes the result through its gamma table
///     (SpideyPC.exe 0x00476790, table 0x005F6910). False keeps the linear lerp of the portable keys.
/// </param>
public sealed record ModelColourPulseChannel(
    IReadOnlyList<Vector4> PacketKeys,
    IReadOnlyList<Vector4> PortableKeys,
    IReadOnlyList<byte> Intervals,
    byte InitialKeyIndex,
    byte InitialAccumulator,
    bool PortableDisplayInterpolation = false)
{
    /// <summary>
    ///     The portable colour <paramref name="amount" /> of the way from one key to the next, as every consumer
    ///     draws it. With <see cref="PortableDisplayInterpolation" /> each key is encoded back to the display colour
    ///     its byte came from, the pair is lerped there and the result is linearized again with the writer's sRGB
    ///     decode (<see cref="PsxGeometryHelpers.DisplayRgbToLinear(Vector4, bool)" /> outside the PS1
    ///     modulation); otherwise the linear keys are lerped as they are. Alpha is lerped as it is in both cases.
    /// </summary>
    /// <param name="keyIndex">The current key.</param>
    /// <param name="nextKeyIndex">The key the current one blends toward.</param>
    /// <param name="amount">The fraction of the current key's interval already spent, 0 to 1.</param>
    internal Vector4 InterpolatePortable(int keyIndex, int nextKeyIndex, float amount)
    {
        var from = PortableKeys[keyIndex];
        var to = PortableKeys[nextKeyIndex];
        if (!PortableDisplayInterpolation)
        {
            return Vector4.Lerp(from, to, amount);
        }

        var display = Vector4.Lerp(LinearToDisplay(from), LinearToDisplay(to), amount);
        return new Vector4(
            DisplayToLinear(display.X),
            DisplayToLinear(display.Y),
            DisplayToLinear(display.Z),
            display.W);
    }

    /// <summary>
    ///     A v6 linear colour back in the display domain its byte came from: the
    ///     sRGB encode that undoes
    ///     <see cref="PsxGeometryHelpers.DisplayRgbToLinear(Vector4, bool)" />
    ///     for a colour outside the PS1 128-neutral modulation, which a corner
    ///     without a packet never uses. Alpha is coverage and stays as it is.
    /// </summary>
    internal static Vector4 LinearToDisplay(Vector4 linear)
    {
        return new Vector4(
            LinearToDisplay(linear.X),
            LinearToDisplay(linear.Y),
            LinearToDisplay(linear.Z),
            linear.W);
    }

    private static float LinearToDisplay(float value)
    {
        value = Math.Max(value, 0f);
        return value <= 0.0031308f
            ? value * 12.92f
            : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }

    /// <summary>
    ///     The sRGB decode of <see cref="PsxGeometryHelpers.DisplayRgbToLinear(Vector4, bool)" /> for a colour
    ///     outside the PS1 128-neutral modulation, written out here so this model type does not call the
    ///     conversion layer.
    /// </summary>
    private static float DisplayToLinear(float value)
    {
        value = Math.Max(value, 0f);
        return value <= 0.04045f
            ? value / 12.92f
            : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }
}
