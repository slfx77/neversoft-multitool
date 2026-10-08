using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Retains one original texture row across filtering and native layout changes.</summary>
internal sealed class TextureBrowserTile : ThumbnailItem<IListEntry>, IListEntry, IDisposable
{
    /// <summary>Observes the existing parent metadata without copying source or export state.</summary>
    [SetsRequiredMembers]
    internal TextureBrowserTile(IListEntry entry)
    {
        Reference = entry;
        Parent = entry is PsxTextureEntry child ? child.Parent : (PsxFileEntry)entry;
        DisplayName = entry is PsxTextureEntry texture ? texture.NameDisplay : Parent.FileName;
        Parent.PropertyChanged += OnParentChanged;
    }

    public PsxFileEntry Parent { get; }
    public bool IsContainer => Reference is PsxFileEntry;
    public bool IsChildEntry => !IsContainer;
    public string FileName => DisplayName;
    public string FolderDisplay => IsContainer ? Parent.FolderDisplay : ((PsxTextureEntry)Reference).PaletteType;
    public string TextureCountDisplay => IsContainer ? Parent.TextureCountDisplay : ((PsxTextureEntry)Reference).DimensionsDisplay;
    public string ExtractedCountDisplay => IsContainer ? Parent.ExtractedCountDisplay : string.Empty;
    public string StatusDisplay => IsContainer ? Parent.StatusDisplay : string.Empty;
    public string ChevronGlyph => IsContainer ? Parent.ChevronGlyph : string.Empty;
    public Visibility ExpanderVisibility => IsContainer ? Parent.ExpanderVisibility : Visibility.Collapsed;
    public Thickness NameIndent => new(IsContainer ? 0 : 20, 0, 0, 0);
    public override string Caption => IsContainer ? Parent.FolderDisplay : ((PsxTextureEntry)Reference).DimensionsDisplay;
    public override string ListCaption => string.Join(" · ", Caption, TextureCountDisplay, StatusDisplay);
    public override string Badge => IsContainer ? Parent.StatusDisplay : ((PsxTextureEntry)Reference).PaletteType;
    public override bool CanRequestThumbnail => Parent.HasTextures;
    public override string Metadata => string.Join(Environment.NewLine,
        new[] { DisplayName, Parent.RelativePath, FolderDisplay, TextureCountDisplay, ExtractedCountDisplay, StatusDisplay }
            .Where(static value => !string.IsNullOrEmpty(value)));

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
