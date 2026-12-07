// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The rows of the Files type filter: which rows a node counts under, and the census of a listing. Every row has
///     its own Shared label, so no two rows read the same (containers have their own "Containers" label). A node with
///     several media counts under each; an archive-named file that a media rule claims counts under its media only.
/// </summary>
internal static class BrowseTypeIds
{
    /// <summary>Folders.</summary>
    public const string Folder = "folder";

    /// <summary>Archives no media rule claims.</summary>
    public const string Archive = "archive";

    /// <summary>Files listed with their members (from step 5).</summary>
    public const string Container = "container";

    /// <summary>Models.</summary>
    public const string Model = "model";

    /// <summary>Levels.</summary>
    public const string Level = "level";

    /// <summary>Game textures.</summary>
    public const string Texture = "texture";

    /// <summary>Bitmap pictures.</summary>
    public const string Image = "image";

    /// <summary>Sound.</summary>
    public const string Audio = "audio";

    /// <summary>Movies.</summary>
    public const string Video = "video";

    /// <summary>Scripts.</summary>
    public const string Script = "script";

    /// <summary>Everything no other row claims.</summary>
    public const string Other = "other";

    private static readonly (string Id, string LabelKey)[] Rows =
    [
        (Folder, "Browser.AssetType.Folder"), (Archive, "Browser.AssetType.Archive"),
        (Container, "Browser.AssetType.Container"), (Model, "Browser.AssetType.Model"),
        (Level, "Browser.AssetType.Map"), (Texture, "Browser.AssetType.Texture"), (Image, "Browser.AssetType.Image"),
        (Audio, "Browser.AssetType.Audio"), (Video, "Browser.AssetType.Video"), (Script, "Browser.AssetType.Script"),
        (Other, "Browser.AssetType.Other")
    ];

    private static readonly (BrowseMedia Media, string Id)[] MediaRows =
    [
        (BrowseMedia.Model, Model), (BrowseMedia.Level, Level), (BrowseMedia.Texture, Texture),
        (BrowseMedia.Bitmap, Image), (BrowseMedia.Audio, Audio), (BrowseMedia.Video, Video),
        (BrowseMedia.Script, Script)
    ];

    private static readonly Dictionary<string, int> RowIndex =
        Rows.Select(static (row, index) => (row.Id, index)).ToDictionary(static row => row.Id, static row => row.index,
            StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<(BrowseNodeKind Kind, BrowseMedia Media), string[]> Known = new();

    /// <summary>Every row in display order with its Shared label key.</summary>
    public static IReadOnlyList<(string Id, string LabelKey)> All => Rows;

    /// <summary>The rows a node counts under.</summary>
    /// <param name="node">A listed node.</param>
    /// <returns>One or more row ids in display order; the same list for every node of the same kind and media.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static IReadOnlyList<string> Of(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Of(node.Kind, node.Media);
    }

    /// <summary>The rows a kind and media count under: the kind's own row for levels, then each media row, else Other.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <returns>One or more row ids in display order.</returns>
    public static IReadOnlyList<string> Of(BrowseNodeKind kind, BrowseMedia media) =>
        Known.GetOrAdd((kind, media), static key => Compute(key.Kind, key.Media));

    /// <summary>Counts a listing per row, in display order, leaving out rows with nothing listed.</summary>
    /// <param name="listing">The nodes the browser lists now.</param>
    /// <param name="cancellationToken">Stops a long census between two nodes.</param>
    /// <returns>The type filter options; a node with several rows is counted under each.</returns>
    /// <exception cref="ArgumentNullException">The listing is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public static IReadOnlyList<BrowserTypeFilterOption> Census(IEnumerable<BrowseNode> listing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var counts = new long[Rows.Length];
        var visited = 0;
        foreach (var node in listing)
        {
            if (++visited % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            foreach (var id in Of(node))
            {
                counts[RowIndex[id]]++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var options = new List<BrowserTypeFilterOption>();
        for (var index = 0; index < Rows.Length; index++)
        {
            if (counts[index] > 0)
            {
                options.Add(new BrowserTypeFilterOption(Rows[index].Id, Rows[index].LabelKey, counts[index]));
            }
        }

        return options;
    }

    /// <summary>Builds one kind and media's rows.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <returns>A new array of row ids.</returns>
    private static string[] Compute(BrowseNodeKind kind, BrowseMedia media)
    {
        if (kind == BrowseNodeKind.Folder)
        {
            return [Folder];
        }

        var ids = new List<string>();
        if (kind == BrowseNodeKind.Archive)
        {
            ids.Add(Archive);
        }
        else if (kind == BrowseNodeKind.Container)
        {
            ids.Add(Container);
        }

        foreach (var (flag, id) in MediaRows)
        {
            if ((media & flag) != 0)
            {
                ids.Add(id);
            }
        }

        if (ids.Count == 0)
        {
            ids.Add(Other);
        }

        return [.. ids];
    }
}
