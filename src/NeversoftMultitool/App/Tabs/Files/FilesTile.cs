// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     One row or tile of the Files browser, kept per node while its tree is shown. Made when the table first reads
///     its row, not when the level is listed.
/// </summary>
internal sealed class FilesTile : ThumbnailItem<BrowseNode>, IDisposable
{
    private readonly Func<BrowseNode, bool> _hasArtwork;
    private ThumbnailArtworkMode _artworkMode;
    private IStringCatalog _catalog;
    private string _folder = string.Empty;
    private string? _size;
    private string? _type;

    /// <summary>Shows a node with the window's current catalog.</summary>
    /// <param name="node">The node of the shown tree.</param>
    /// <param name="catalog">The window's current display catalog.</param>
    /// <param name="hasArtwork">Whether a picture can be made for a node; asked each time the gallery realizes the tile.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    [SetsRequiredMembers]
    internal FilesTile(BrowseNode node, IStringCatalog catalog, Func<BrowseNode, bool> hasArtwork)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(hasArtwork);
        _catalog = catalog;
        _hasArtwork = hasArtwork;
        Reference = node;
        DisplayName = node.DisplayName;
        RefreshMetadata(catalog);
    }

    /// <summary>The node this tile shows.</summary>
    public BrowseNode Node => Reference;

    /// <summary>The type in Details and on thumbnail cards: the media the name claims, or the kind's name.</summary>
    public string TypeDisplay => _type ??= FilesDisplayText.Type(Reference).Resolve(_catalog);

    /// <summary>The Size column: bytes, KB, MB or GB; empty for a level or an unknown length.</summary>
    public string SizeDisplay => _size ??= FilesDisplayText.Size(Reference.Size)?.Resolve(_catalog) ?? string.Empty;

    /// <summary>The row's relative folder, empty for immediate children.</summary>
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
                OnPropertyChanged(nameof(ListDetails));
            }
        }
    }

    /// <inheritdoc />
    public override string Caption => TypeDisplay;

    /// <summary>Keep subfolder context in Details without widening the table or the thumbnail captions.</summary>
    public override string ListDetails => _folder.Length == 0 ? TypeDisplay : $"{TypeDisplay} · {_folder}";

    /// <summary>The file's size at the end of the card's caption line; empty for a level or an unknown length.</summary>
    public override string Detail => SizeDisplay;

    /// <summary>The file's type in a box while the card has no picture, such as PSH or VAB; folders keep their glyph.</summary>
    public override string TypeLabel => Reference.IsEnterable
        ? string.Empty
        : System.IO.Path.GetExtension(Reference.Name).TrimStart('.').ToUpperInvariant();

    /// <summary>How many members a listed container holds (a PSX's textures); empty for everything else.</summary>
    public override string Badge =>
        Reference.Kind == BrowseNodeKind.Container && Reference.ChildState == BrowseChildState.Loaded
            ? Reference.Children.Count.ToString("N0", _catalog.Culture)
            : string.Empty;

    /// <summary>"Files.Item." and the node's path, unique where two rows share a name.</summary>
    public override string AutomationKey => FilesDisplayText.ItemAutomationId(Reference);

    /// <summary>
    ///     Whether the tile asks for a picture: textures and bitmaps from step 5; model tiles, posters and art arrive
    ///     in steps 7 to 9. Everything else keeps its glyph.
    /// </summary>
    public override bool CanRequestThumbnail => _hasArtwork(Reference);

    /// <inheritdoc />
    public override ThumbnailArtworkMode ArtworkMode => _artworkMode;

    /// <summary>Applies the treatment of the producer that accepted this particular occurrence.</summary>
    internal void SetArtworkMode(ThumbnailArtworkMode mode)
    {
        if (_artworkMode == mode)
        {
            return;
        }
        _artworkMode = mode;
        OnPropertyChanged(nameof(ArtworkMode));
    }

    /// <inheritdoc />
    public override string NoArtworkGlyph => GlyphOf(Reference);

    /// <inheritdoc />
    public override string Metadata => string.Join(Environment.NewLine,
        new[] { DisplayName, Reference.Path, TypeDisplay, SizeDisplay }.Where(static text => text.Length > 0));

    /// <summary>
    ///     Resolves the type and size again after the window's language changed, or after an open settled the node's
    ///     kind: a file that became a container shows its member count and its new glyph.
    /// </summary>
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
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(BadgeVisibility));
        OnPropertyChanged(nameof(NoArtworkGlyph));
        OnPropertyChanged(nameof(PlaceholderGlyph));
        RefreshMetadata(catalog);
    }

    /// <summary>Releases the tile's native artwork state and its check's callbacks when its tree is replaced.</summary>
    public void Dispose()
    {
        ClearExportCheck();
        Reset();
    }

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
