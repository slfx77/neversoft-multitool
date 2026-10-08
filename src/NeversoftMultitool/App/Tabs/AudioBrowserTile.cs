using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Adapts an exact audio file or cached sample without changing its playback or conversion identity.</summary>
internal sealed class AudioBrowserTile : ThumbnailItem<IListEntry>, IListEntry, IDisposable
{
    private IStringCatalog _catalog;

    /// <summary>Observes the original parent while retaining the original file or sample reference.</summary>
    /// <param name="entry">The original scanned file or lazily enumerated sample.</param>
    /// <param name="catalog">The current application language.</param>
    [SetsRequiredMembers]
    internal AudioBrowserTile(IListEntry entry, IStringCatalog catalog)
    {
        Reference = entry;
        Parent = entry is AudioSampleEntry child ? child.Parent : (AudioFileEntry)entry;
        DisplayName = entry is AudioSampleEntry sample ? sample.IndexDisplay : Parent.FileName;
        _catalog = catalog;
        Parent.PropertyChanged += OnParentChanged;
        PropertyChanged += OnMetadataChanged;
        RefreshMetadata(catalog);
    }

    /// <summary>The original owning file; equal filenames never identify a sample.</summary>
    public AudioFileEntry Parent { get; }
    /// <summary>Whether this row is an original file rather than a cached child.</summary>
    public bool IsParent => Reference is AudioFileEntry;
    /// <summary>Preserves the table's existing hierarchy grouping.</summary>
    public bool IsChildEntry => !IsParent;
    /// <summary>The original filename or authored sample identifier.</summary>
    public string FileName => DisplayName;
    /// <summary>The source-relative path retained as display metadata.</summary>
    public string RelativePath => Parent.RelativePath;
    /// <summary>The existing folder column or child codec details.</summary>
    public string FolderDisplay => Reference is AudioSampleEntry sample ? sample.InfoDisplay : Parent.FolderDisplay;
    /// <summary>The original invariant codec label for sorting.</summary>
    public string AudioFormat => Reference is AudioSampleEntry sample ? sample.Encoding : Parent.AudioFormat;
    /// <summary>The existing codec and recovery display label.</summary>
    public string AudioFormatDisplay => IsParent ? Parent.AudioFormatDisplay : AudioFormat;
    /// <summary>The discovered child count for numeric sorting; unopened banks and sample rows have no count.</summary>
    public int? SampleCount => IsParent ? Parent.CachedChildren?.Count : null;
    /// <summary>The cached child count, including zero, or an explicit unknown value for unopened banks.</summary>
    public string SampleCountDisplay => (IsParent && (Parent.IsExpandable || Parent.CachedChildren is not null), SampleCount) switch
    {
        (false, _) => string.Empty,
        (true, { } count) => count.ToString(System.Globalization.CultureInfo.CurrentCulture),
        _ => Unknown
    };
    /// <summary>The measured original duration, with admitted artwork metadata as an optional fallback.</summary>
    public double? DurationSeconds => Reference is AudioSampleEntry sample ? sample.DurationSeconds
        : Parent.DurationSeconds ?? MediaMetadata?.Duration?.TotalSeconds;
    /// <summary>A localized unknown value rather than an invented duration for independent bank sounds.</summary>
    public string DurationDisplay => DurationSeconds is >= 0 and var seconds && double.IsFinite(seconds)
        ? TimeDisplay.Format(TimeSpan.FromSeconds(seconds)) : Unknown;
    /// <summary>The original encoded payload size for numeric sorting.</summary>
    public long Size => Reference is AudioSampleEntry sample ? sample.DataSize : Parent.Size;
    /// <summary>The existing source size display.</summary>
    public string SizeDisplay => Reference is AudioSampleEntry sample ? sample.SizeDisplay : Parent.SizeDisplay;
    /// <summary>The original parent conversion result; child rows are never separate conversion jobs.</summary>
    public ExtractionStatus Status => IsParent ? Parent.Status : ExtractionStatus.Pending;
    /// <summary>The existing status brush.</summary>
    public SolidColorBrush StatusColor => Parent.StatusColor;
    /// <summary>The localized conversion result for the original parent.</summary>
    public string StatusDisplay => Status switch
    {
        ExtractionStatus.Processing => _catalog.GetString("BitmapBrowser.StatusProcessing"),
        ExtractionStatus.Done => _catalog.GetString("BitmapBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("BitmapBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("BitmapBrowser.StatusSkipped"),
        _ => string.Empty
    };
    /// <summary>The existing native expansion glyph.</summary>
    public string ChevronGlyph => IsParent ? Parent.ChevronGlyph : string.Empty;
    /// <summary>Shows an expander only for actual containers.</summary>
    public Visibility ExpanderVisibility => IsParent ? Parent.ExpanderVisibility : Visibility.Collapsed;
    /// <summary>The accessible current action for the row's expansion button.</summary>
    public string ExpansionLabel => _catalog.GetString(Parent.IsExpanded ? "AudioBrowser.Collapse" : "AudioBrowser.Expand");
    /// <summary>Preserves indentation for cached bank samples.</summary>
    public Thickness NameIndent => new(IsParent ? 0 : 16, 0, 0, 0);
    /// <summary>The required duration below each filename or sample identifier.</summary>
    public override string Caption => DurationDisplay;
    /// <summary>Complete compact list fallback metadata.</summary>
    public override string ListCaption => string.Join(" · ", AudioFormatDisplay, DurationDisplay, SizeDisplay);
    /// <summary>The existing conversion result, independent of artwork generation.</summary>
    public override string Badge => StatusDisplay;
    /// <summary>A native music-note fallback when artwork is absent or inapplicable.</summary>
    public override string NoArtworkGlyph => "\uE8D6";
    /// <summary>Banks and child samples never trigger decoding merely to paint a tile.</summary>
    public override bool CanRequestThumbnail => Reference is AudioFileEntry file && AudioBrowserThumbnailProducer.IsEligible(file);
    /// <summary>Full original metadata remains accessible even when table columns or tile captions are truncated.</summary>
    public override string Metadata => string.Join(Environment.NewLine, new[]
    {
        Field("UI.FileName", FileName), Parent.FileName, RelativePath,
        Field("AudioBrowser.SourcePath", Parent.Source.DisplayName),
        Field("UI.Folder", Parent.FolderDisplay), Field("UI.Format", AudioFormatDisplay),
        Field("UI.Samples", SampleCountDisplay), Field("UI.Duration", DurationDisplay),
        Field("UI.Size", SizeDisplay), StatusDisplay.Length > 0 ? Field("UI.Status", StatusDisplay) : string.Empty,
        Parent.AudioNotice, Parent.Details,
        Reference is AudioSampleEntry sample ? sample.InfoDisplay : null,
        Reference is AudioSampleEntry child ? child.UnavailableReason : null
    }.Where(static value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));
    /// <summary>The current explicit unknown value.</summary>
    private string Unknown => _catalog.GetString("AudioBrowser.Unknown");

    /// <summary>Formats a metadata field without changing its machine value.</summary>
    /// <param name="key">Localized label identifier.</param>
    /// <param name="value">Original or localized display value.</param>
    /// <returns>A translated field, or no field for an inapplicable value.</returns>
    private string Field(string key, string value) => value.Length == 0 ? string.Empty
        : _catalog.Format("AudioBrowser.Metadata.Field", _catalog.GetString(key), value);

    /// <summary>Updates retained bindings without replacing artwork, source or playback.</summary>
    /// <param name="catalog">The current window catalog.</param>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        _catalog = catalog;
        RefreshRow();
        RefreshMetadata(catalog);
    }

    /// <summary>Refreshes forwarded columns after metadata, expansion or conversion changes.</summary>
    /// <param name="sender">The original parent row.</param>
    /// <param name="args">The changed original property.</param>
    private void OnParentChanged(object? sender, PropertyChangedEventArgs args) => RefreshRow();

    /// <summary>Updates duration columns when an independent artwork probe supplies missing metadata.</summary>
    /// <param name="sender">This retained tile.</param>
    /// <param name="args">The changed thumbnail property.</param>
    private void OnMetadataChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MediaMetadata))
        {
            OnPropertyChanged(nameof(DurationSeconds));
            OnPropertyChanged(nameof(DurationDisplay));
        }
    }

    /// <summary>Publishes only mutable visual columns, preserving exact original row identity.</summary>
    internal void RefreshRow()
    {
        foreach (var property in new[] { nameof(SampleCount), nameof(SampleCountDisplay), nameof(DurationSeconds),
            nameof(DurationDisplay), nameof(Status), nameof(StatusDisplay), nameof(StatusColor),
            nameof(ChevronGlyph), nameof(ExpanderVisibility), nameof(ExpansionLabel) })
        {
            OnPropertyChanged(property);
        }
        RefreshMetadata();
    }

    /// <summary>Rejects pending pixels and detaches parent notifications before source retirement.</summary>
    public void Dispose()
    {
        IsRealized = false;
        Parent.PropertyChanged -= OnParentChanged;
        PropertyChanged -= OnMetadataChanged;
        Reset();
    }
}
