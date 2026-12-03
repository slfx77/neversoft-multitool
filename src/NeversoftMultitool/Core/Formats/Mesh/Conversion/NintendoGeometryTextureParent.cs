// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves a Wii GX geometry member's authored texture-parent key in its original PAK.</summary>
internal static class NintendoGeometryTextureParent
{
    private const uint GeometryType = 0x7EA7357B;
    private const uint TextureType = 0x8BFA5E8E;

    internal static bool TrySelect(ArchiveAssetSource source, out ArchiveEntry? texture)
    {
        texture = null;
        if (source.Backend.Type != ArchiveAssetType.Pak ||
            !source.Backend.ArchivePath.EndsWith(".pak.ngc", StringComparison.OrdinalIgnoreCase) ||
            source.Entry is not { PakTypeHash: GeometryType, PakParentChecksum: not 0 } geometry)
        {
            return false;
        }

        var candidates = source.Backend.Entries.Where(entry =>
            entry.PakTypeHash == TextureType && entry.PakAssetChecksum == geometry.PakParentChecksum).Take(2).ToArray();
        if (candidates is [var original])
        {
            texture = original;
        }

        // Once the geometry declares its owner, a different member cannot substitute for it.
        return true;
    }
}
