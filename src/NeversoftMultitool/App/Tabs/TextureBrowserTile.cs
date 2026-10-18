using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Retains one original texture row across filtering and native layout changes.</summary>
internal sealed class TextureBrowserTile : ThumbnailItem<IListEntry>, IListEntry, IDisposable
{
    private IStringCatalog _catalog;

    /// <summary>Observes the existing parent metadata without copying source or export state.</summary>
    /// <param name="entry">The original container or texture row retained by the source owner.</param>
    /// <param name="catalog">The current application display catalog.</param>
    /// <exception cref="ArgumentNullException">The display catalog is null.</exception>
    [SetsRequiredMembers]
    internal TextureBrowserTile(IListEntry entry, IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        Reference = entry;
        Parent = entry is PsxTextureEntry child ? child.Parent : (PsxFileEntry)entry;
        DisplayName = entry is PsxTextureEntry texture ? texture.NameDisplay : Parent.FileName;
        Parent.PropertyChanged += OnParentChanged;
        RefreshMetadata(catalog);
    }

    public PsxFileEntry Parent { get; }
    public bool IsContainer => Reference is PsxFileEntry;
    public bool IsChildEntry => !IsContainer;
    public string FileName => DisplayName;
    public string FolderDisplay => IsContainer ? Parent.FolderDisplay : ((PsxTextureEntry)Reference).PaletteType;
    public string TextureCountDisplay => IsContainer ? Parent.TextureCountDisplay : ((PsxTextureEntry)Reference).DimensionsDisplay;
    public string ExtractedCountDisplay => IsContainer ? Parent.ExtractedCountDisplay : string.Empty;
    /// <summary>The current-language status for a container; the original operation status remains unchanged.</summary>
    public string StatusDisplay => (IsContainer ? Parent.Status : ExtractionStatus.Pending) switch
    {
        ExtractionStatus.Processing => _catalog.GetString("BitmapBrowser.StatusProcessing"),
        ExtractionStatus.Done => _catalog.GetString("BitmapBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("BitmapBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("BitmapBrowser.StatusSkipped"),
        _ => string.Empty
    };
    public string ChevronGlyph => IsContainer ? Parent.ChevronGlyph : string.Empty;
    public Visibility ExpanderVisibility => IsContainer ? Parent.ExpanderVisibility : Visibility.Collapsed;
    public Thickness NameIndent => new(IsContainer ? 0 : 20, 0, 0, 0);
    public override string Caption => IsContainer ? Parent.FolderDisplay : ((PsxTextureEntry)Reference).DimensionsDisplay;
    public override string ListCaption => string.Join(" · ", Caption, TextureCountDisplay, StatusDisplay);
    /// <summary>Uses the same localized container status as the list, while retaining child palette labels.</summary>
    public override string Badge => IsContainer ? StatusDisplay : ((PsxTextureEntry)Reference).PaletteType;
    public override bool CanRequestThumbnail => Parent.HasTextures;
    public override string Metadata => string.Join(Environment.NewLine,
        new[] { DisplayName, Parent.RelativePath, FolderDisplay, TextureCountDisplay, ExtractedCountDisplay, StatusDisplay }
            .Where(static value => !string.IsNullOrEmpty(value)));

    /// <summary>Refreshes current-language status, badges and tooltips while retaining artwork and export checks.</summary>
    /// <param name="catalog">The replacement catalog from the existing window language owner.</param>
    /// <exception cref="ArgumentNullException">The display catalog is null.</exception>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
        RefreshMetadata(catalog);
    }

    /// <summary>Refreshes existing bindings when background counts or extraction status are published.</summary>
    private void OnParentChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(TextureCountDisplay));
        OnPropertyChanged(nameof(ExtractedCountDisplay));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(ChevronGlyph));
        OnPropertyChanged(nameof(ExpanderVisibility));
        RefreshMetadata();
    }

    /// <summary>Detaches metadata and check callbacks before the original source retires.</summary>
    public void Dispose()
    {
        Parent.PropertyChanged -= OnParentChanged;
        ClearExportCheck();
        Reset();
    }
}
