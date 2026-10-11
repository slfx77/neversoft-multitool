using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Lit;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains original ordinary-DDM interpretation and companion catalog metadata after material preparation.</summary>
/// <param name="File">The parsed original objects, materials and geometry.</param>
/// <param name="Name">The original model name used for companion resolution.</param>
/// <param name="DdxTextureNames">All first-wins, case-insensitive DDX texture stems; null when no companion exists.</param>
/// <param name="Lights">Optional parsed companion lights.</param>
/// <remarks>Decoded images belong to the prepared document. This metadata carries no encoded texture arrays,
/// temporary snapshot, source cursor or resource requiring retirement; the original source stays with its caller.</remarks>
public sealed record DdmNativeSource(
    DdmFile File,
    string Name,
    IReadOnlyList<string>? DdxTextureNames,
    List<LitLight>? Lights)
    : ModelNativeSource(ModelSourceKind.Ddm);
