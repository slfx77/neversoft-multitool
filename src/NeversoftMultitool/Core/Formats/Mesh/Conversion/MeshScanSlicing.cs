namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Selects each browser's supported content from one shared scan.
/// </summary>
/// <remarks>
///     DDM geometry remains a mesh asset even when a PSX companion supplies placements.
///     Such rows appear in both browsers without changing their original source facts.
///     Other formats retain their existing routing. Scanning is expensive and archive-backed,
///     so both browsers reuse the same rows instead of opening another source.
/// </remarks>
public static class MeshScanSlicing
{
    /// <summary>Whether one scanned row belongs in <paramref name="slice" />.</summary>
    public static bool Includes(MeshScanSlice slice, in MeshLevelFacts facts)
    {
        // Preserve individually openable sky and editor shell geometry alongside models.
        // Their owning park previews already load these scenes through the level manifest.
        if (facts.IsThps3Ps2ParkComponent || facts.IsThps4PcParkComponent || facts.IsThugPs2ParkComponent ||
            facts.IsThug2XbxParkComponent || facts.IsPspRemixParkComponent)
        {
            return slice != MeshScanSlice.Levels;
        }

        return slice switch
        {
            MeshScanSlice.Levels => MeshLevelPolicy.IsLevelContent(facts),
            MeshScanSlice.Models => facts.FileName?.EndsWith(".ddm", StringComparison.OrdinalIgnoreCase) == true ||
                                    !MeshLevelPolicy.IsLevelContent(facts),
            _ => true
        };
    }
}
