namespace NeversoftMultitool.Core.Formats.Wgt;

/// <summary>
///     Inspection-only representation of a compiled cutscene-head mesh-scaling weight map.
///     Applying it requires the selected skater profile's bone scales and an authoritative
///     companion-mesh vertex-order binding.
/// </summary>
public sealed class CutsceneWeightMapDocument
{
    public required CutsceneWeightMapPlatform Platform { get; init; }
    public required uint Version { get; init; }
    public required int SerializedSize { get; init; }
    public required string SerializedSha256 { get; init; }
    public required CutsceneWeightMapVertex[] Vertices { get; init; }
}
