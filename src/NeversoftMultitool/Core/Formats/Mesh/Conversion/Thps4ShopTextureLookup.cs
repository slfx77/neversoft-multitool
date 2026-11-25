// SPDX-License-Identifier: 0BSD
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Finds a shop replacement's original draw and unique texture in the selected part's dictionary.</summary>
internal static class Thps4ShopTextureLookup
{
    internal static uint? Find(string name, IReadOnlyDictionary<uint, int> ownersByKey, IReadOnlySet<uint> used)
    {
        return FindSource(name, ownersByKey.ContainsKey) is { } key && ownersByKey[key] == 1 && used.Contains(key)
            ? key : null;
    }

    internal static uint? FindSource(string name, Func<uint, bool> containsKey)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        // CTexDict::get_source_texture searches these converter key multiples in order, then its generated MIP name.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        foreach (var spelling in new[] { name, name[..^4] + "_auto32m0.png" })
        {
            var hash = QbChecksum.HashLower(spelling);
            foreach (var multiplier in multipliers)
            {
                var checksum = unchecked(hash * multiplier);
                if (containsKey(checksum))
                {
                    return checksum;
                }
            }
        }
        return null;
    }
}
