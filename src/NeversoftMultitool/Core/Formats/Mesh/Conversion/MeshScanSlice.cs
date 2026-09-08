namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Which half of a scan a tab shows.</summary>
public enum MeshScanSlice
{
    /// <summary>Everything the scanner found.</summary>
    All,

    /// <summary>Level-scale content only (the Levels tab).</summary>
    Levels,

    /// <summary>Everything that is not level-scale (Meshes &amp; Characters).</summary>
    Models
}
