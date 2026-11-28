// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class Ps2WorldzoneSectorTint
{
    /// <summary>Returns the RGB multiplier selected for a proved prelit textured level draw.</summary>
    internal static uint? Resolve(Ps2GeomLeaf leaf, Ps2WorldzoneLevelTint preset, IReadOnlyDictionary<uint, uint> lightGroups)
    {
        // Retail VU dispatches 60 and 62 call instructions 884–899. Slot 72 adjusts UV then jumps
        // to slot 60's entry. The kernel scales prelit RGB, clamps at 255 and truncates; it never writes alpha.
        if (leaf.SourceGsContext.DrawDispatch is not (60 or 62 or 72) || leaf.LevelNode?.SectorColour is not { } path ||
            !lightGroups.TryGetValue(path.Sector, out var group))
        {
            return null;
        }
        uint colour;
        if (group == preset.LightGroup)
        {
            colour = preset.Colour;
        }
        else if (group == preset.ResetLightGroup)
        {
            colour = Ps2WorldzoneLevelTint.ResetColour;
        }
        else
        {
            return null;
        }
        // CGeomNode::SetColor (0x1D3D50) clears COLOURED only for this exact neutral word.
        // The distinct A=129 reset word keeps an active neutral-RGB override.
        const uint neutral = 0x80808080;
        return path.BelowSector ?? (colour == neutral ? path.AboveSector ?? neutral : colour);
    }
}
