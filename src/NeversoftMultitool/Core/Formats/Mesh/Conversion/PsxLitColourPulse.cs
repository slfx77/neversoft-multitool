// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     An engine-lit corner whose colour-table entry a pulse rewrites: the pulse, and the light
///     <c>M3dAsm_GetDynamicLighting</c> stored for the corner's normal.
/// </summary>
/// <remarks>
///     <para>
///         M3d_PreprocessPulsingColours writes the pulse's bytes into the colour table, and M3dAsm_ProcessPolys then
///         draws a lit Gouraud corner as the table entry it reads at draw time times the light stored for its normal
///         (<see cref="PsxEngineLight.Shade" />), so a lit corner pulses in the game through its own light. In the
///         THPS2 prototype ProcessPolys loads s4 from pColourTable (0x8009998C-0x80099990), and its lit Gouraud helper
///         (0x8009A6D4/0x8009A6FC) runs <c>andi t0,t0,0x3FC; addu t0,t0,s4; lw t0,0(t0)</c>, moves the entry into the
///         GTE colour register and the light word stored for the corner's normal (<c>lw t1,3204(t3)</c>, unpacked) into
///         IR1-IR3, then runs DCPL. A flat face takes its own word +8 instead (0x80099BD4-0x80099BEC), so only Gouraud
///         corners pulse this way.
///     </para>
///     <para>
///         The same helper is in every executable on hand except Apocalypse's, with s4 loaded from the build's own
///         pColourTable in each (read by hand on 2026-12-07); <see cref="PsxSurfaceEffectProfile.LightsColourTableEntries" />
///         carries that, and the packet route refuses a lit pulsed corner where it is false. The last pulse on an entry
///         wins, as the engine writes the entries in order.
///     </para>
/// </remarks>
/// <param name="Pulse">The pulse on the corner's colour-table entry.</param>
/// <param name="Light">The light stored for the corner's normal, in 4.12 fixed point per channel.</param>
internal readonly record struct PsxLitColourPulse(PsxColourPulse Pulse, (int R, int G, int B) Light)
{
    /// <summary>The pulses on a lit face's four corners.</summary>
    /// <param name="file">The face's file, whose pulses and colour table the corners read.</param>
    /// <param name="mesh">The face's mesh, whose normals are lit.</param>
    /// <param name="face">An engine-lit face.</param>
    /// <param name="light">The rig the item is drawn with.</param>
    /// <param name="itemTransform">The item's placement, whose rotation turns the normals into the world-fixed light.</param>
    /// <returns>Each corner's pulse and light, or null for a corner whose entry no pulse rewrites.</returns>
    internal static (PsxLitColourPulse? C0, PsxLitColourPulse? C1, PsxLitColourPulse? C2, PsxLitColourPulse? C3) Resolve(
        PsxMeshFile? file, PsxMesh mesh, PsxFace face, PsxEngineLight light, Matrix4x4 itemTransform)
    {
        if (file is null || file.ColourPulses.Count == 0 || !face.IsGouraud)
        {
            return default;
        }

        var pulses = file.ColourPulses;
        PsxLitColourPulse? Corner(byte entry, int slot)
        {
            PsxColourPulse? pulse = null;
            foreach (var candidate in pulses)
            {
                if (candidate.ColourIndex == entry && candidate.Keys.Length != 0)
                {
                    pulse = candidate;
                }
            }

            return pulse is not null && PsxEngineLightBake.StoredCornerLight(mesh, face, slot, light, itemTransform) is { } stored
                ? new PsxLitColourPulse(pulse, stored)
                : null;
        }

        var c0 = Corner(face.R, 0);
        return (c0, Corner(face.G, 1), Corner(face.B, 2), face.IsQuad ? Corner(face.Mode, 3) : c0);
    }
}
