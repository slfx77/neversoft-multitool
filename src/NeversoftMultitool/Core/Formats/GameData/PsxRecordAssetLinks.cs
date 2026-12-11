// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Resolves authored PS1 record filenames inside their own source directory or disc tree.</summary>
internal sealed class PsxRecordAssetLinks(IEnumerable<AssetReference> assets, StringComparer comparer)
{
    private readonly ILookup<string, AssetReference> _byName =
        assets.ToLookup(asset => Path.GetFileName(asset.Path), comparer);

    internal static bool IsLinkableFilename(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".bmp" or ".psx" or ".str" or ".trg" => true,
        _ => false
    };

    internal AssetReference? Resolve(string recordPath, string authoredPath)
    {
        var parent = recordPath[..(recordPath.LastIndexOf('/') + 1)];
        var relative = authoredPath.Replace('\\', '/');
        var name = Path.GetFileName(relative);
        var exact = parent + relative;
        var candidates = _byName[name];
        var direct = candidates.Where(asset => comparer.Equals(asset.Path, exact)).Take(2).ToArray();
        if (direct.Length != 0)
        {
            return direct is [var match] ? match : null;
        }

        // A bare resource name can be below the executable's directory. Path-bearing values retain their original path.
        if (!comparer.Equals(name, relative))
        {
            return null;
        }

        return candidates.Where(asset => asset.Path.Length >= parent.Length &&
                comparer.Equals(asset.Path[..parent.Length], parent))
            .Take(2).ToArray() is [var found] ? found : null;
    }
}
