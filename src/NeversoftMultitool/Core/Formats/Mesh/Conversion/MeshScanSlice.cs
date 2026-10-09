namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Which supported rows from one shared scan a browser shows.</summary>
public enum MeshScanSlice
{
    /// <summary>Everything the scanner found.</summary>
    All,

    /// <summary>Level-scale content only (the Levels tab).</summary>
    Levels,

    /// <summary>Mesh assets, including DDM with companion placements, and existing non-level content.</summary>
    Models
}
