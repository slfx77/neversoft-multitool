namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A detector plane bucket: canonical normal components quantised to
///     1/1000, followed by signed plane distance quantised to 1/100.
/// </summary>
internal readonly record struct PsxCoplanarPlaneKey(int X, int Y, int Z, int Distance);
