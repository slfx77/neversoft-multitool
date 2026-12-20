// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Resolves authored PS1 record filenames inside their own source directory or disc tree.</summary>
internal sealed class PsxRecordAssetLinks(IEnumerable<AssetReference> assets, StringComparer sourcePaths)
{
    private static readonly StringComparer AuthoredNames = StringComparer.OrdinalIgnoreCase;
    private readonly ILookup<string, AssetReference> _byName =
        assets.ToLookup(asset => Path.GetFileName(asset.Path), AuthoredNames);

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
        // The source owns the record's directory. The disc's authored names are case-insensitive within it.
        var candidates = _byName[name].Where(asset => asset.Path.Length >= parent.Length &&
            sourcePaths.Equals(asset.Path[..parent.Length], parent));
        var direct = candidates.Where(asset => AuthoredNames.Equals(asset.Path[parent.Length..], relative))
            .Take(2).ToArray();
        if (direct.Length != 0)
        {
            return direct is [var match] ? match : null;
        }

        // A bare resource name can be below the executable's directory. Path-bearing values retain their original path.
        if (!AuthoredNames.Equals(name, relative))
        {
            return null;
        }

        return candidates.Take(2).ToArray() is [var found] ? found : null;
    }
}
