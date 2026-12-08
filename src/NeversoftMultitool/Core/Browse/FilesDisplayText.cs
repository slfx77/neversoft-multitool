// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The catalog expressions Files shows for a node's kind, media, type and size. They are resolved with the
///     window's current catalog, so a language change only resolves them again.
/// </summary>
internal static class FilesDisplayText
{
    private const long Kibibyte = 1024;

    private static readonly (BrowseMedia Flag, string Key)[] MediaKeys =
    [
        (BrowseMedia.Model, "Files.Media.Model"), (BrowseMedia.Level, "Files.Media.Level"),
        (BrowseMedia.Texture, "Files.Media.Texture"), (BrowseMedia.Bitmap, "Files.Media.Bitmap"),
        (BrowseMedia.Audio, "Files.Media.Audio"), (BrowseMedia.Video, "Files.Media.Video"),
        (BrowseMedia.Script, "Files.Media.Script")
    ];

    private static readonly ConcurrentDictionary<(BrowseNodeKind Kind, BrowseMedia Media), DocumentText> Types = new();

    /// <summary>Every catalog key this class can produce, for the catalog test.</summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        "Files.Kind.Folder", "Files.Kind.Archive", "Files.Kind.Container", "Files.Kind.File", "Files.Kind.Member",
        .. MediaKeys.Select(static media => media.Key), "Files.Type.List", "Files.Size.Bytes",
        "Files.Size.Kilobytes", "Files.Size.Megabytes", "Files.Size.Gigabytes"
    ];

    /// <summary>The kind's name: Folder, Archive, Container, File or Member.</summary>
    /// <param name="kind">The node kind.</param>
    /// <returns>The kind's catalog expression.</returns>
    public static DocumentText Kind(BrowseNodeKind kind) => DocumentText.Resource(kind switch
    {
        BrowseNodeKind.Folder => "Files.Kind.Folder",
        BrowseNodeKind.Archive => "Files.Kind.Archive",
        BrowseNodeKind.Container => "Files.Kind.Container",
        BrowseNodeKind.Member => "Files.Kind.Member",
        _ => "Files.Kind.File"
    });

    /// <summary>The media a node holds as one list ("Model, Texture"), or null for none.</summary>
    /// <param name="media">The node media.</param>
    /// <returns>The list's catalog expression, or null.</returns>
    public static DocumentText? Media(BrowseMedia media)
    {
        DocumentText? list = null;
        foreach (var (flag, key) in MediaKeys)
        {
            if ((media & flag) == 0)
            {
                continue;
            }

            var item = DocumentText.Resource(key);
            list = list is null ? item : DocumentText.Resource("Files.Type.List", list, item);
        }

        return list;
    }

    /// <summary>The Type column: the media list, or the kind's name when the name claims no media.</summary>
    /// <param name="node">A listed node.</param>
    /// <returns>The type's catalog expression, shared by every node of the same kind and media.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static DocumentText Type(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Type(node.Kind, node.Media);
    }

    /// <summary>The Type column for a kind and media, without a node: the text a sort by Type compares.</summary>
    /// <param name="kind">The node kind.</param>
    /// <param name="media">The node media.</param>
    /// <returns>The type's catalog expression, the same one every node of that kind and media shows.</returns>
    public static DocumentText Type(BrowseNodeKind kind, BrowseMedia media) =>
        Types.GetOrAdd((kind, media),
            static key => key.Kind == BrowseNodeKind.Folder ? Kind(key.Kind) : Media(key.Media) ?? Kind(key.Kind));

    /// <summary>
    ///     A row's automation identifier: "Files.Item." and the node's path from the source root, so two rows with one
    ///     name (Psx/Ps1/bits.psx and Psx/Xbox/bits.psx) differ. Not shown, so not from the catalog.
    /// </summary>
    /// <param name="node">A listed node.</param>
    /// <returns>For example "Files.Item.Psx/Ps1/bits.psx".</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public static string ItemAutomationId(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return "Files.Item." + node.Path;
    }

    /// <summary>A byte length in bytes, KB, MB or GB, or null when the length is unknown.</summary>
    /// <param name="bytes">The listed length.</param>
    /// <returns>The size's catalog expression, or null.</returns>
    public static DocumentText? Size(long? bytes)
    {
        if (bytes is not { } length || length < 0)
        {
            return null;
        }

        if (length < Kibibyte)
        {
            return DocumentText.Resource("Files.Size.Bytes", length);
        }

        if (length < Kibibyte * Kibibyte)
        {
            return DocumentText.Resource("Files.Size.Kilobytes", length / (double)Kibibyte);
        }

        return length < Kibibyte * Kibibyte * Kibibyte
            ? DocumentText.Resource("Files.Size.Megabytes", length / (double)(Kibibyte * Kibibyte))
            : DocumentText.Resource("Files.Size.Gigabytes", length / (double)(Kibibyte * Kibibyte * Kibibyte));
    }
}
