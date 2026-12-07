// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Recovers a transparent background from two opaque pictures of one scene, drawn over black and over white.</summary>
/// <remarks>
///     A PS1 blend equation works on the final frame-buffer colours, so a scene that uses one is drawn opaque.
///     Where the two pictures agree the pixel is solid, and where they differ by the whole range it is background.
///     In between, coverage is the largest agreement of the three channels, so a glow over nothing keeps the
///     colour the PS1 shows over black. One coverage value cannot hold a different mix per channel: over a light
///     backdrop an additive or subtractive surface is an approximation.
/// </remarks>
internal static class DisplayMatte
{
    /// <summary>Combines the two pictures into straight-alpha pixels.</summary>
    /// <param name="onBlack">Tightly packed RGBA8 pixels of the scene over black; alpha is ignored.</param>
    /// <param name="onWhite">The same view over white.</param>
    /// <returns>RGBA8 pixels whose colour over black reproduces <paramref name="onBlack" />.</returns>
    /// <exception cref="ArgumentException">The pictures differ in size or are not whole pixels.</exception>
    internal static byte[] Combine(ReadOnlySpan<byte> onBlack, ReadOnlySpan<byte> onWhite)
    {
        if (onBlack.Length != onWhite.Length || onBlack.Length % 4 != 0)
        {
            throw new ArgumentException("A matte needs two pictures of the same size.", nameof(onWhite));
        }
        var rgba = new byte[onBlack.Length];
        for (var offset = 0; offset < rgba.Length; offset += 4)
        {
            var coverage = 0;
            for (var channel = 0; channel < 3; channel++)
            {
                var difference = Math.Max(0, onWhite[offset + channel] - onBlack[offset + channel]);
                coverage = Math.Max(coverage, 255 - difference);
            }
            if (coverage == 0)
            {
                continue;
            }
            for (var channel = 0; channel < 3; channel++)
            {
                rgba[offset + channel] = (byte)Math.Min(255, (onBlack[offset + channel] * 255 + coverage / 2) / coverage);
            }
            rgba[offset + 3] = (byte)coverage;
        }
        return rgba;
    }
}
