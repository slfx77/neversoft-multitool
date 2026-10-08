using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml.Media;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Adapts an original model or level row for Shared list and thumbnail presentation.</summary>
internal sealed class MeshBrowserTile : ThumbnailItem<MeshFileEntry>, IListEntry, IDisposable
{
    private IStringCatalog _catalog;

    /// <summary>Observes current row metadata without copying preview identity or checked export state.</summary>
    /// <param name="entry">The exact scanned model or level occurrence.</param>
    /// <param name="catalog">The current application display catalog.</param>
    [SetsRequiredMembers]
    internal MeshBrowserTile(MeshFileEntry entry, IStringCatalog catalog)
    {
        Reference = entry;
        DisplayName = entry.FileName;
        _catalog = catalog;
        entry.PropertyChanged += OnEntryChanged;
        RefreshMetadata(catalog);
    }

    /// <summary>The original source row used by preview, navigation, and export.</summary>
    public MeshFileEntry Entry => Reference;
    /// <summary>Model and level entries are root rows in the shared table.</summary>
    public bool IsChildEntry => false;
    /// <summary>The original display filename used for table sorting.</summary>
    public string FileName => Entry.FileName;
    /// <summary>The original physical or archive display path, never used as occurrence authority.</summary>
    public string FilePath => Entry.FilePath;
    /// <summary>The source-relative display path.</summary>
    public string RelativePath => Entry.RelativePath;
    /// <summary>The original invariant format classifier used for sorting.</summary>
    public string Format => Entry.Format;
    /// <summary>The existing format display value.</summary>
    public string FormatDisplay => Entry.FormatDisplay;
    /// <summary>The existing object count used for numeric sorting.</summary>
    public int ObjectCount => Entry.ObjectCount;
    /// <summary>The existing mesh count used for numeric sorting.</summary>
    public int MeshCount => Entry.MeshCount;
    /// <summary>The current triangle count used for numeric sorting.</summary>
    public int TriangleCount => Entry.TriangleCount;
    /// <summary>The original object-count presentation.</summary>
    public string ObjectsDisplay => Entry.ObjectsDisplay;
    /// <summary>The original mesh-count presentation.</summary>
    public string MeshesDisplay => Entry.MeshesDisplay;
    /// <summary>The original triangle-count presentation, including its unmeasured empty state.</summary>
    public string TrianglesDisplay => Entry.TrianglesDisplay;
    /// <summary>The invariant conversion status used for sorting.</summary>
    public ExtractionStatus Status => Entry.Status;
    /// <summary>The existing status brush used by the application table.</summary>
    public SolidColorBrush StatusColor => Entry.StatusColor;
    /// <summary>The current conversion status resolved through the shared window language.</summary>
    public string StatusDisplay => Status switch
    {
        ExtractionStatus.Processing => _catalog.GetString("BitmapBrowser.StatusProcessing"),
        ExtractionStatus.Done => _catalog.GetString("BitmapBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("BitmapBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("BitmapBrowser.StatusSkipped"),
        _ => string.Empty
    };
    /// <summary>Compact format metadata below each cached image.</summary>
    public override string Caption => FormatDisplay;
    /// <summary>List fallback metadata without replacing the authored table columns.</summary>
    public override string ListCaption => string.Join(" · ", FormatDisplay, ObjectsDisplay, MeshesDisplay, TrianglesDisplay);
    /// <summary>The existing conversion state shown independently of thumbnail preparation.</summary>
    public override string Badge => StatusDisplay;
    /// <summary>The shared model placeholder remains visible for unsupported synthetic rows.</summary>
    public override string NoArtworkGlyph => "\uE7F4";
    /// <summary>Full column metadata and untruncated original paths for tooltips and assistive technology.</summary>
    public override string Metadata => string.Join(Environment.NewLine,
        new[]
        {
            Field("UI.FileName", FileName),
            RelativePath,
            Field("MeshBrowser.SourcePath", FilePath),
            Entry.Source.DisplayName,
            Field("UI.Format", FormatDisplay),
            Field("UI.Objects", ObjectsDisplay),
            Field("Explore.Meshes", MeshesDisplay),
            Field("UI.Triangles", TriangleCount > 0 ? TrianglesDisplay : _catalog.GetString("MeshBrowser.Unknown")),
            StatusDisplay.Length == 0 ? string.Empty : Field("UI.Status", StatusDisplay)
        }.Where(static text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal));

    /// <summary>Formats a labeled metadata value through the application language catalog.</summary>
    /// <param name="labelKey">The centralized label identifier.</param>
    /// <param name="value">The source value to display unchanged.</param>
    /// <returns>A translated label and original value.</returns>
    private string Field(string labelKey, string value) =>
        _catalog.Format("MeshBrowser.Metadata.Field", _catalog.GetString(labelKey), value);

    /// <summary>Updates existing captions without changing artwork, checks, or source identity.</summary>
    /// <param name="catalog">The current window catalog.</param>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
        RefreshMetadata(catalog);
    }

    /// <summary>Forwards status, count, and check updates from the authoritative original row.</summary>
    /// <param name="sender">The original model or level row.</param>
    /// <param name="args">The changed original property.</param>
    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MeshFileEntry.IsChecked))
        {
            RefreshExportCheck();
            return;
        }
        OnPropertyChanged(args.PropertyName);
        RefreshMetadata();
    }

    /// <summary>Rejects pending artwork and detaches original-row observers before source retirement.</summary>
    public void Dispose()
    {
        IsRealized = false;
        Entry.PropertyChanged -= OnEntryChanged;
        ClearExportCheck();
        Reset();
    }
}
