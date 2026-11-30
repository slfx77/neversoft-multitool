using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Supplies a DS model's texture images: the bank its display list draws from,
///     and the texel bytes for a record in that bank. Both live in the GOB container
///     rather than beside the model, so the caller owns the lookup.
/// </summary>
public sealed record NdsTextureSource(
    IReadOnlyList<NdsTextureEntry> Bank,
    Func<uint, byte[]?> ReadTexels)
{
    /// <summary>The game can bind one texture record to every sub-object of a player board.</summary>
    internal bool OverrideMaterialSlots { get; init; }
}
