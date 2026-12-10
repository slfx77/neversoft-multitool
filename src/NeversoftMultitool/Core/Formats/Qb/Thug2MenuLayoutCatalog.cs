// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The recognized menus and platform evidence from one open source.</summary>
internal sealed record Thug2MenuLayoutCatalog(IReadOnlyList<Thug2MenuLayout> Menus, bool IsPc)
{
    private const int MaximumScriptBytes = 2 * 1024 * 1024;
    private const string MenuDirectory = "scripts/game/menu/";
    private const string PcDataArchive = "pre/AP_scripts.ppd";
    private const string PcDataIndex = "pre/AP_scripts.ppf";

    internal static async Task<Thug2MenuLayoutCatalog> ReadAsync(IAssetSource source, CancellationToken token)
    {
        var layouts = new List<Thug2MenuLayout>();
        var pcMarkers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[]? buffer = null;
        await foreach (var entry in source.EnumerateAsync(cancellationToken: token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            var path = entry.Reference.Path;
            if (path.EndsWith(PcDataArchive, StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(PcDataIndex, StringComparison.OrdinalIgnoreCase))
            {
                pcMarkers.Add(path);
            }

            var name = Path.GetFileName(path);
            if (entry.Length is 0 or > MaximumScriptBytes ||
                (!name.Equals("gamemenu_options.qb", StringComparison.OrdinalIgnoreCase) &&
                 !name.Equals("gamemenu_pause.qb", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            buffer ??= new byte[MaximumScriptBytes + 1];
            await using var stream = await source.OpenReadAsync(entry.Reference, token).ConfigureAwait(false);
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token)
                .ConfigureAwait(false);
            if (count is > 0 and <= MaximumScriptBytes)
            {
                using var input = new MemoryStream(buffer, 0, count, writable: false);
                var file = QbFile.Parse(input, name, token);
                layouts.AddRange(Thug2MenuLayoutReader.Read(file, entry.Reference, token));
            }
        }

        var unpackedCopies = new HashSet<string>(source.PathComparer);
        foreach (var layout in layouts)
        {
            var path = layout.Source.Path;
            if (PcMenuRoot(path, pcMarkers) is { } root)
            {
                unpackedCopies.Add(root + "pre/qb_scripts/" + path[root.Length..]);
            }
        }

        layouts.RemoveAll(layout => unpackedCopies.Contains(layout.Source.Path));
        return new Thug2MenuLayoutCatalog(layouts,
            layouts.Count > 0 && layouts.All(layout => PcMenuRoot(layout.Source.Path, pcMarkers) is not null));
    }

    private static string? PcMenuRoot(string path, HashSet<string> markers)
    {
        var menu = path.LastIndexOf(MenuDirectory, StringComparison.OrdinalIgnoreCase);
        if (menu < 0 || menu > 0 && path[menu - 1] != '/')
        {
            return null;
        }

        var root = path[..menu];
        return markers.Contains(root + PcDataArchive) && markers.Contains(root + PcDataIndex) ? root : null;
    }
}
