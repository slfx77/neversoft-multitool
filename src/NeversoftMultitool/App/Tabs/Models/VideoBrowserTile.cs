using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml.Media;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Adapts one existing video entry to shared browsing without copying its conversion or preview state.</summary>
internal sealed class VideoBrowserTile : ThumbnailItem<SfdFileEntry>, IDisposable
{
    private IStringCatalog _catalog;
    private IStringCatalog _sharedCatalog;
    private bool _disposed;
    private readonly bool _canRequestThumbnail;
    private readonly Func<bool> _canChangeCheck;

    /// <summary>Borrows the exact operation entry and observes its UI-thread metadata updates.</summary>
    /// <param name="entry">The existing loose-file or archive occurrence.</param>
    /// <param name="catalog">The current application display catalog.</param>
    /// <param name="sharedCatalog">The corresponding shared display catalog.</param>
    /// <param name="canRequestThumbnail">Whether this occurrence has an admitted decoder and a retained streaming source.</param>
    /// <param name="canChangeCheck">Revalidates the exact source attachment before a delayed visual changes its original check.</param>
    [SetsRequiredMembers]
    internal VideoBrowserTile(SfdFileEntry entry, IStringCatalog catalog, IStringCatalog sharedCatalog,
        bool canRequestThumbnail = false, Func<bool>? canChangeCheck = null)
    {
        _canRequestThumbnail = canRequestThumbnail;
        _canChangeCheck = canChangeCheck ?? (static () => true);
        Reference = entry;
        DisplayName = entry.FileName;
        _catalog = catalog;
        _sharedCatalog = sharedCatalog;
        entry.PropertyChanged += OnEntryChanged;
        PropertyChanged += OnThumbnailMetadataChanged;
    }

    /// <summary>The original sortable filename, including its extension.</summary>
    public string FileName => Reference.FileName;
    /// <summary>The complete original source identity displayed by the existing list.</summary>
    public string FilePath => Reference.FilePath;
    /// <summary>The original relative folder caption.</summary>
    public string FolderDisplay => Reference.FolderDisplay;
    /// <summary>The original duration column; unavailable timing remains an empty legacy sort value.</summary>
    public string DurationDisplay => Reference.DurationDisplay;
    /// <summary>The original resolution column, updated by the existing probe or preview.</summary>
    public string ResolutionDisplay => Reference.ResolutionDisplay;
    /// <summary>The original stored-size caption and sort value.</summary>
    public string SizeDisplay => Reference.SizeDisplay;
    /// <summary>The original operation status used for sorting.</summary>
    public ExtractionStatus Status => Reference.Status;
    /// <summary>The current localized caption; pending keeps its original empty table value.</summary>
    public string StatusDisplay => Status switch
    {
        ExtractionStatus.Processing => _catalog.GetString("BitmapBrowser.StatusProcessing"),
        ExtractionStatus.Done => _catalog.GetString("BitmapBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("BitmapBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("BitmapBrowser.StatusSkipped"),
        _ => string.Empty
    };
    /// <summary>The existing status color, including in-flight conversion updates.</summary>
    public SolidColorBrush StatusColor => Reference.StatusColor;
    /// <summary>The same check used by the conversion controller in both browser layouts.</summary>
    public override bool IsChecked
    {
        get => Reference.IsChecked;
        set
        {
            if (!_disposed && _canChangeCheck() && Reference.IsChecked != value)
            {
                Reference.IsChecked = value;
            }
        }
    }
    /// <summary>Enables the shared native checkbox independently of preview selection.</summary>
    public override bool CanCheck => true;
    /// <summary>Requests a lazy poster only when an adapter retains the actual source required by its decoder.</summary>
    public override bool CanRequestThumbnail => _canRequestThumbnail;
    /// <summary>The video marker explicitly denotes an entry whose poster is not available.</summary>
    public override string NoArtworkGlyph => "\uE714";
    /// <summary>A known duration or explicit unavailable timing below the filename.</summary>
    public override string Caption
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DurationDisplay))
            {
                return DurationDisplay;
            }
            return MediaMetadata?.Duration is { } duration ? TimeDisplay.Format(duration)
                : _sharedCatalog.GetString("Playback.UnknownDuration");
        }
    }
    /// <summary>The original resolution or a localized unknown marker without changing its sort value.</summary>
    public string ResolutionCaption
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ResolutionDisplay))
            {
                return ResolutionDisplay;
            }
            return MediaMetadata is { VideoWidth: { } width, VideoHeight: { } height } ? $"{width}x{height}"
                : Known(ResolutionDisplay);
        }
    }
    /// <summary>The original stored size or a localized unknown marker without changing its sort value.</summary>
    public string SizeCaption => Known(SizeDisplay);
    /// <summary>The original resolution and size facts for the default shared list fallback.</summary>
    public override string ListCaption => string.Join(" | ", Caption, ResolutionCaption, SizeCaption);
    /// <summary>The original conversion status, without inventing source-format provenance.</summary>
    public override string Badge => StatusDisplay;

    /// <summary>Includes every existing table field, full paths and the independent conversion check.</summary>
    public override string Metadata => string.Join(Environment.NewLine,
        Fact("UI.FileName", FileName), FilePath, Reference.RelativePath,
        Fact("UI.Folder", FolderDisplay), Fact("UI.Duration", Caption),
        Fact("UI.Resolution", ResolutionCaption), Fact("UI.Size", SizeCaption),
        Fact("UI.Status", Status == ExtractionStatus.Pending ? _catalog.GetString("VideoBrowser.Pending") : StatusDisplay),
        Fact("VideoBrowser.Selection", _catalog.GetString(IsChecked ? "VideoBrowser.Included" : "VideoBrowser.Excluded")));

    /// <summary>Refreshes display-only facts without changing source, checks, sort keys or playback.</summary>
    /// <param name="catalog">The replacement application display catalog.</param>
    /// <param name="sharedCatalog">The corresponding shared display catalog.</param>
    internal void SetDisplayCatalog(IStringCatalog catalog, IStringCatalog sharedCatalog)
    {
        if (_disposed)
        {
            return;
        }
        _catalog = catalog;
        _sharedCatalog = sharedCatalog;
        OnPropertyChanged(nameof(StatusDisplay));
        RefreshMetadata();
        OnPropertyChanged(nameof(ResolutionCaption));
        OnPropertyChanged(nameof(SizeCaption));
    }

    /// <summary>Forwards original property names to the schema template and shared sort projection.</summary>
    /// <param name="sender">The original operation entry.</param>
    /// <param name="args">The original UI-thread metadata or check notification.</param>
    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }
        if (args.PropertyName == nameof(SfdFileEntry.IsChecked))
        {
            NotifyCheckStateChanged();
        }
        else
        {
            OnPropertyChanged(args.PropertyName);
        }
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(ResolutionCaption));
        OnPropertyChanged(nameof(SizeCaption));
        OnPropertyChanged(nameof(ListCaption));
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(BadgeVisibility));
        OnPropertyChanged(nameof(Metadata));
    }

    /// <summary>Refreshes poster-admitted metadata without changing the original probe/sort values or playback.</summary>
    /// <param name="sender">This retained tile.</param>
    /// <param name="args">The Shared loader's media metadata publication.</param>
    private void OnThumbnailMetadataChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!_disposed && args.PropertyName == nameof(MediaMetadata))
        {
            RefreshMetadata();
            OnPropertyChanged(nameof(ResolutionCaption));
        }
    }

    /// <summary>Makes missing display metadata explicit without changing original serialized fields.</summary>
    /// <param name="value">The legacy display-only column value.</param>
    /// <returns>The original value or a localized unknown marker.</returns>
    private string Known(string value) => string.IsNullOrWhiteSpace(value) ? _catalog.GetString("VideoBrowser.ValueUnknown") : value;

    /// <summary>Formats an accessible metadata label with an untruncated value.</summary>
    /// <param name="key">The invariant application label key.</param>
    /// <param name="value">The display-only value.</param>
    /// <returns>One complete metadata line.</returns>
    private string Fact(string key, string value) => _catalog.Format("VideoBrowser.Fact", _catalog.GetString(key), value);

    /// <summary>Detaches the borrowed entry; ongoing operations retain ownership of that entry.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Reference.PropertyChanged -= OnEntryChanged;
        PropertyChanged -= OnThumbnailMetadataChanged;
        Reset();
    }
}
