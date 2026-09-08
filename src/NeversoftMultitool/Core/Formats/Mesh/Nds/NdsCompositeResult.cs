using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>What one composited model set turned out to hold.</summary>
public sealed record NdsCompositeResult(
    ModelDocument Document,
    int Pieces,
    int NamedPieces,
    int LiftedDecals,
    int Entities,
    int SkyPieces);
