using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Preserves the Mesh Converter tab's historical output stems while making
///     archive virtual paths safe to feed into collision planning.
/// </summary>
internal static class MeshBatchOutputNaming
{
    public static string ConversionStem(string displayPath)
    {
        var stem = displayPath.EndsWith(MeshTypeDetector.N64ModelSuffix, StringComparison.OrdinalIgnoreCase)
            ? MeshTypeDetector.GetN64BundleStem(displayPath)
            : MeshTypeDetector.GetStem(displayPath);
        return SafeStem(stem);
    }

    public static string RenderStem(string displayPath)
    {
        return SafeStem(MeshTypeDetector.GetStem(displayPath));
    }

    private static string SafeStem(string stem)
    {
        return string.IsNullOrWhiteSpace(stem) ? "mesh" : stem;
    }
}
