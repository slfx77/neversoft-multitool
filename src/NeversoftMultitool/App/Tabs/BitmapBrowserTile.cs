using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Adapts one original bitmap row without turning its export check into preview selection.</summary>
internal sealed class BitmapBrowserTile : ThumbnailItem<BitmapThumbnailReference>, IListEntry, IDisposable
{
    private IStringCatalog _catalog = SharedStrings.Create();

    /// <summary>Snapshots decode inputs while keeping current conversion status and width provenance observable.</summary>
    [SetsRequiredMembers]
    internal BitmapBrowserTile(RleFileEntry entry)
    {
        Reference = new BitmapThumbnailReference(entry, DecodeWidth(entry));
        DisplayName = entry.FileName;
        entry.PropertyChanged += OnEntryChanged;
    }

    /// <summary>The original scanned row used for preview and conversion dispatch.</summary>
    public RleFileEntry Entry => Reference.Entry;
    /// <summary>Identifies every bitmap as a root row in the native table's grouping contract.</summary>
    public bool IsChildEntry => false;
    /// <summary>The original filename, independent of its full source identity.</summary>
    public string FileName => Entry.FileName;
    /// <summary>The original containing path shown by the native folder column.</summary>
    public string FolderDisplay => Entry.FolderDisplay;
    /// <summary>The current detected or overridden width, preserving the original override marker.</summary>
    public string WidthDisplay => Entry.WidthDisplay;
    /// <summary>The current numeric width used by the native column's sort operation.</summary>
    public int EffectiveWidth => Entry.EffectiveWidth;
    /// <summary>The original input's conversion status resolved through the current application language.</summary>
    public string StatusDisplay => Entry.Status switch
    {
        ExtractionStatus.Processing => _catalog.GetString("BitmapBrowser.StatusProcessing"),
        ExtractionStatus.Done => _catalog.GetString("BitmapBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("BitmapBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("BitmapBrowser.StatusSkipped"),
        _ => string.Empty
    };
    /// <summary>The last conversion failure retained for tooltips and assistive technology.</summary>
    public string ConversionError => Entry.ConversionError;
    /// <summary>Compact thumbnail metadata containing path context and width provenance.</summary>
    public override string Caption => string.Join(" · ", FolderDisplay, WidthDescription);
    /// <summary>Fuller list metadata including the current conversion status.</summary>
    public override string ListCaption => string.Join(" · ", Caption, StatusDisplay);
    /// <summary>The original conversion status used as the thumbnail's status marker.</summary>
    public override string Badge => StatusDisplay;
    /// <summary>Admits artwork only for extensions routed by the existing bitmap decoder.</summary>
    public override bool CanRequestThumbnail => BitmapFile.IsSupportedExtension(FileName);
    /// <summary>Untruncated original paths, width provenance, format preview limits and conversion diagnostics.</summary>
    public override string Metadata => string.Join(Environment.NewLine,
        new[] { FileName, Entry.RelativePath, Entry.Source.DisplayName, WidthDescription, FrameDescription, StatusDisplay, ConversionError }
            .Where(static value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));

    /// <summary>Explains the known width's provenance while preserving failed detection as unknown.</summary>
    private string WidthDescription
    {
        get
        {
            if (EffectiveWidth <= 0)
            {
                return _catalog.GetString("BitmapBrowser.WidthUnknown");
            }
            if (BitmapFile.HasSelfDescribedDimensions(FileName))
            {
                return _catalog.Format("BitmapBrowser.HeaderWidth", EffectiveWidth);
            }
            if (Entry.WidthOverride.HasValue)
            {
                return _catalog.Format("BitmapBrowser.ManualWidth", EffectiveWidth);
            }
            return _catalog.Format("BitmapBrowser.AutoWidth", EffectiveWidth);
        }
    }
    /// <summary>Describes the existing GIF/TIFF first-image decode limit without implying a discovered frame count.</summary>
    private string FrameDescription
    {
        get
        {
            if (BitmapFile.IsTiffExtension(FileName))
            {
                return _catalog.GetString("BitmapBrowser.FirstTiffLevel");
            }
            if (FileName.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                return _catalog.GetString("BitmapBrowser.FirstGifFrame");
            }
            return string.Empty;
        }
    }

    /// <summary>Normalizes ignored standard-image overrides so they cannot invalidate identical artwork.</summary>
    internal static int DecodeWidth(RleFileEntry entry) =>
        BitmapFile.HasSelfDescribedDimensions(entry.FileName) ? 0 : entry.EffectiveWidth;

    /// <summary>Refreshes application metadata through the same current catalog as shared diagnostics.</summary>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
        RefreshMetadata(catalog);
    }

    /// <summary>Updates metadata bindings; the presentation replaces a tile if its captured decode width changes.</summary>
    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(WidthDisplay));
        OnPropertyChanged(nameof(EffectiveWidth));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(ConversionError));
        RefreshMetadata();
    }

    /// <summary>Rejects pending artwork and releases observers before a width or source replacement.</summary>
    public void Dispose()
    {
        IsRealized = false;
        Entry.PropertyChanged -= OnEntryChanged;
        ClearExportCheck();
        Reset();
    }
}
