// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>One row or tile of the Files browser, kept per node while its tree is shown.</summary>
internal sealed class FilesTile : ThumbnailItem<BrowseNode>, IDisposable
{
    private IStringCatalog _catalog;
    private string _folder = string.Empty;
    private string? _size;
    private string? _type;

    /// <summary>Shows a node with the window's current catalog.</summary>
    /// <param name="node">The node of the shown tree.</param>
    /// <param name="catalog">The window's current display catalog.</param>
    /// <exception cref="ArgumentNullException">The node or catalog is null.</exception>
    [SetsRequiredMembers]
    internal FilesTile(BrowseNode node, IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        Reference = node;
        DisplayName = node.Name;
        RefreshMetadata(catalog);
    }

    /// <summary>The node this tile shows.</summary>
    public BrowseNode Node => Reference;

    /// <summary>The Name column and its sort key.</summary>
    public string FileName => DisplayName;

    /// <summary>The Type column: the media the name claims, or the kind's name.</summary>
    public string TypeDisplay => _type ??= FilesDisplayText.Type(Reference).Resolve(_catalog);

    /// <summary>The Size column's sort key; -1 for a level or an unknown length, so they sort first.</summary>
    public long SizeBytes => Reference.Size ?? -1;

    /// <summary>The Size column: bytes, KB, MB or GB; empty for a level or an unknown length.</summary>
    public string SizeDisplay => _size ??= FilesDisplayText.Size(Reference.Size)?.Resolve(_catalog) ?? string.Empty;

    /// <summary>The Folder column: the row's folder below the shown level, empty for the level's own children.</summary>
    public string FolderDisplay
    {
        get => _folder;
        internal set
        {
            var folder = value ?? string.Empty;
            if (!string.Equals(_folder, folder, StringComparison.Ordinal))
            {
                _folder = folder;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Metadata));
            }
        }
    }

    /// <inheritdoc />
    public override string Caption => TypeDisplay;

    /// <inheritdoc />
    public override string Badge => string.Empty;

    /// <summary>"Files.Item." and the node's path, unique where two rows share a name.</summary>
    public override string AutomationKey => FilesDisplayText.ItemAutomationId(Reference);

    /// <summary>Glyph tiles only in step 2; pictures, model tiles, posters and art arrive in steps 5 to 9.</summary>
    public override bool CanRequestThumbnail => false;

    /// <inheritdoc />
    public override string NoArtworkGlyph => GlyphOf(Reference);

    /// <inheritdoc />
    public override string Metadata => string.Join(Environment.NewLine,
        new[] { DisplayName, Reference.Path, TypeDisplay, SizeDisplay }.Where(static text => text.Length > 0));

    /// <summary>Resolves the type and size again after the window's language changed.</summary>
    /// <param name="catalog">The replacement catalog.</param>
    /// <exception cref="ArgumentNullException">The catalog is null.</exception>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _type = null;
        _size = null;
        OnPropertyChanged(nameof(TypeDisplay));
        OnPropertyChanged(nameof(SizeDisplay));
        RefreshMetadata(catalog);
    }

    /// <summary>Releases the tile's native artwork state when its tree is replaced.</summary>
    public void Dispose() => Reset();

    /// <summary>The Segoe Fluent Icons glyph for a node without artwork.</summary>
    /// <param name="node">The node.</param>
    /// <returns>One code point.</returns>
    private static string GlyphOf(BrowseNode node)
    {
        if (node.Kind == BrowseNodeKind.Folder)
        {
            return "";
        }

        var media = node.Media;
        if ((media & BrowseMedia.Model) != 0)
        {
            return "";
        }

        if ((media & BrowseMedia.Level) != 0)
        {
            return "";
        }

        if ((media & (BrowseMedia.Texture | BrowseMedia.Bitmap)) != 0)
        {
            return "";
        }

        if ((media & BrowseMedia.Audio) != 0)
        {
            return "";
        }

        if ((media & BrowseMedia.Video) != 0)
        {
            return "";
        }

        if ((media & BrowseMedia.Script) != 0)
        {
            return "";
        }

        return node.Kind is BrowseNodeKind.Archive or BrowseNodeKind.Container ? "" : "";
    }
}
