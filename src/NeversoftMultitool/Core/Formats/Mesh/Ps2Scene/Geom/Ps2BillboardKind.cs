namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

public enum Ps2BillboardKind
{
    ScreenAligned,
    LongAxis,
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "UnusedMember.Global",
        Justification = "Preserves the documented ShortAxis billboard metadata label and native variant; current decoding distinguishes screen-aligned and long-axis leaves.")]
    ShortAxis
}
