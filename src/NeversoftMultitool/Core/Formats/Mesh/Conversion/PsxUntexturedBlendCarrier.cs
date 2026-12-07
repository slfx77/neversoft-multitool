// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The viewer packet (<c>_PSX_COLOR_0</c>) of an untextured semi-transparent PS1 face: the face's packet RGB,
///     unchanged, with an alpha that is the weight the viewer's blend equation for that ABR rate applies.
/// </summary>
/// <remarks>
///     <para>
///         M3dAsm_ProcessPolys gives such a primitive its RGBs colour as it is and only adds the ABR bits to its
///         draw-mode word, so the GPU combines that colour with the frame buffer per channel: rate 0 = B/2 + F/2,
///         1 = B + F, 2 = B - F, 3 = B + F/4. M3d_PreprocessPulsingColours writes a pulse's R, G and B straight into
///         the RGBs entry, so a pulsed glow keeps its hue on the console.
///     </para>
///     <para>
///         The viewer draws rate 0 as <c>F·a + B·(1 - a)</c>, rates 1 and 3 as <c>B + F·a</c> and rate 2 as
///         <c>B·(1 - a) - F</c>; with the alphas written here each one is the GPU equation. The reduced stand-ins
///         the portable <c>COLOR_0</c> keeps (<see cref="PsxGeometryHelpers.ApplyPsxUntexturedBlend(int, Vector4)" />:
///         white or black with alpha max(R, G, B)) draw under the same equations exactly as they always have, so a
///         file written before this carrier existed, or a face that never retained its packet, looks unchanged.
///     </para>
/// </remarks>
internal static class PsxUntexturedBlendCarrier
{
    /// <summary>The viewer packet for one corner.</summary>
    /// <param name="blendRate">The face's ABR rate, 0 to 3.</param>
    /// <param name="packet">The corner's packet colour in display RGB (bytes / 255), opaque.</param>
    /// <returns>The packet RGB with the rate's blend weight as alpha.</returns>
    internal static Vector4 ToViewerPacket(int blendRate, Vector4 packet)
    {
        return blendRate switch
        {
            // B + F.
            1 => packet,
            // B - F keeps all of the background, so none of it is replaced.
            2 => packet with { W = 0f },
            // B + F/4.
            3 => packet with { W = packet.W * 0.25f },
            // B/2 + F/2.
            _ => packet with { W = packet.W * 0.5f }
        };
    }
}
