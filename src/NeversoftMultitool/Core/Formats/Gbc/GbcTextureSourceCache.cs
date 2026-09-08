using System.Runtime.CompilerServices;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     One immutable snapshot per AssetSource identity. Each scan creates new source
///     objects, so rescans refresh bytes; old catalogs are released with their source.
///     Export separately verifies the held physical source against the snapshot hash.
/// </summary>
internal static class GbcTextureSourceCache
{
    private static readonly ConditionalWeakTable<AssetSource, Slot> Slots = new();

    public static GbcTextureCatalog Get(AssetSource source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        var slot = Slots.GetValue(source, static _ => new Slot());
        lock (slot.Gate)
        {
            token.ThrowIfCancellationRequested();
            // Assign only after complete successful construction. Failed or
            // cancelled initialization never poisons a later retry.
            return slot.Catalog ??= GbcTextureCatalog.Load(source.ReadBytes(), token);
        }
    }

    private sealed class Slot
    {
        public readonly object Gate = new();
        public GbcTextureCatalog? Catalog;
    }
}
