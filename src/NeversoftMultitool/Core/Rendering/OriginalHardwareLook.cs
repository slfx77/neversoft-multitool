// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     The limits of the original hardware that a viewer can copy when the user asks for them: texture addresses
///     interpolated in screen space, which bends a texture across a face seen at an angle (the PS1 GPU), and a frame
///     buffer of fewer colours behind the console's dither (the PS1's 15 bits, the PS2's 16-bit buffers). Every viewer
///     takes its starting value from <see cref="Default" />; exported GLB and .blend files never carry either.
/// </summary>
/// <param name="WarpedTextures">Texture addresses interpolate in screen space, as the PS1 GPU interpolates them.</param>
/// <param name="ReducedColors">Colours are cut to the frame buffer's depth after the console's dither.</param>
internal readonly record struct OriginalHardwareLook(bool WarpedTextures, bool ReducedColors)
{
    /// <summary>Gets the look every viewer starts with: neither limit, so a place is seen without the console's.</summary>
    internal static OriginalHardwareLook Default => new(WarpedTextures: false, ReducedColors: false);
}
