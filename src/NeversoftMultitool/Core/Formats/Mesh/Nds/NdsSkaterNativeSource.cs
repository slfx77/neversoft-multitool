using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>GX material state on the playable body and board of one DS skater.</summary>
internal sealed record NdsSkaterNativeSource() : ModelNativeSource(ModelSourceKind.NdsModel)
{
    internal Dictionary<int, NdsLevelSurface> Surfaces { get; } = [];
    internal NdsSkaterPortrait? Portrait { get; set; }
    internal NdsSkaterSelectionClip? SelectionClip { get; init; }
}
