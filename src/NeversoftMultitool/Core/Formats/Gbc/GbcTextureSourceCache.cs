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
            return slot.Catalog ??= GbcTextureCatalog.Load(ReadCartridge(source, token), token);
        }
    }

    internal static byte[] ReadCartridge(AssetSource source, CancellationToken token)
    {
        using var input = source.OpenRead(token);
        var length = input.Length;
        if (length is not (1_048_576 or 2_097_152))
        {
            throw new InvalidDataException("Unsupported GBC image cartridge extent.");
        }

        var cartridge = new byte[(int)length];
        input.ReadExactly(cartridge);
        token.ThrowIfCancellationRequested();
        return cartridge;
    }

    private sealed class Slot
    {
        public readonly object Gate = new();
        public GbcTextureCatalog? Catalog;
    }
}
