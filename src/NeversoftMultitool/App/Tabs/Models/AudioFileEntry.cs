using Microsoft.UI.Xaml;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool;

public class AudioFileEntry : BaseFileEntry, IListEntry
{
    private string? _details;
    private double? _durationSeconds;
    private bool _isExpanded;
    private int _sampleCount;
    private List<AudioSampleEntry>? _cachedChildren;

    public required string FileName { get; init; }
    public required string AudioFormat { get; init; }
    public string? AudioNotice { get; init; }

    public string AudioFormatDisplay => (AudioNotice, AudioFormat) switch
    {
        (null, _) => AudioFormat,
        (_, "OTA") => "OTA (synthesized)",
        (_, "MIDI") => "MIDI (SoundFont)",
        _ => $"{AudioFormat} (recovered)"
    };

    public string AudioFormatToolTip => Details ?? AudioNotice ?? AudioFormat;
    public required AssetSource Source { get; init; }
    public string RelativePath { get; init; } = "";
    public required long Size { get; init; }

    /// <summary>Whether standard, PMF or late-platform admission resolved metadata, including an explicitly unknown duration.</summary>
    internal bool StandardMetadataPrepared { get; init; }

    internal IReadOnlyList<AudioCueSheetBinding> CueSheets { get; init; } = [];
    internal N64RomAudioSession? N64Session { get; init; }
    internal GbcThps3AudioCatalog? GbcWaveCatalog { get; init; }

    /// <summary>Catalog diagnostics or export result, retained on the parent row.</summary>
    public string? Details
    {
        get => _details;
        set
        {
            _details = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AudioFormatToolTip));
        }
    }

    public string SizeDisplay => Size switch
    {
        >= 1_073_741_824 => $"{Size / 1_073_741_824.0:F1} GB",
        >= 1_048_576 => $"{Size / 1_048_576.0:F1} MB",
        >= 1_024 => $"{Size / 1_024.0:F1} KB",
        _ => $"{Size} B"
    };

    /// <summary>
    ///     Playable timeline length for stream formats. Sound-bank parents stay
    ///     null because their samples are independent sounds, not one timeline.
    /// </summary>
    public double? DurationSeconds
    {
        get => _durationSeconds;
        set
        {
            var duration = value is > 0 && double.IsFinite(value.Value) ? value : null;
            if (Nullable.Equals(_durationSeconds, duration))
            {
                return;
            }

            _durationSeconds = duration;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DurationDisplay));
        }
    }

    public string DurationDisplay => _durationSeconds is { } duration
        ? TimeDisplay.Format(TimeSpan.FromSeconds(duration))
        : "";

    protected override string ProcessingVerb => "Converting...";

    /// <summary>
    ///     Whether this format supports expand/collapse (VAB, KAT, FSB3, THAW XMA and a
    ///     GAX GBA ROM have multiple samples, songs or owned cues). XA files are only
    ///     expandable once a background probe has found more than one interleaved
    ///     channel — single-channel XA stays a flat, directly-previewable row.
    /// </summary>
    public bool IsExpandable =>
        GbcWaveCatalog is not null || AudioFormat is "VAB" or "KAT" or "FSB3" or "THAW XMA" or "GAX" or "Zodiac SFX" or "N64 ROM"
        || (AudioFormat == "XA" && CachedChildren is { Count: > 0 });

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChevronGlyph));
        }
    }

    public string ChevronGlyph => IsExpandable switch
    {
        false => "",
        true => _isExpanded ? "\uE70D" : "\uE76C"
    };

    /// <summary>
    ///     Single-sample formats hide the expander button entirely instead of
    ///     rendering a dead blank glyph in the chevron column.
    /// </summary>
    public Visibility ExpanderVisibility => IsExpandable ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Directory portion of the relative path, for the Folder column.</summary>
    public string FolderDisplay =>
        Path.GetDirectoryName(RelativePath.Replace("::", "/"))?.Replace('\\', '/') ?? "";

    /// <summary>
    ///     Cached child sample entries, populated on first expand.
    /// </summary>
    internal List<AudioSampleEntry>? CachedChildren => Volatile.Read(ref _cachedChildren);

    /// <summary>Publishes one stable child list even when the preview and expanded bank finish concurrently.</summary>
    internal List<AudioSampleEntry> CacheChildren(List<AudioSampleEntry> children) =>
        Interlocked.CompareExchange(ref _cachedChildren, children, null) ?? children;

    internal int ExpandRequestVersion { get; set; }

    public int SampleCount
    {
        get => _sampleCount;
        set
        {
            _sampleCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SampleCountDisplay));
        }
    }

    public string SampleCountDisplay => _sampleCount > 0 ? _sampleCount.ToString() : "";

    public bool IsChildEntry => false;

    /// <summary>
    ///     Re-evaluates the expander UI after <see cref="CachedChildren" /> is
    ///     populated off-thread (the XA channel probe). UI thread only.
    /// </summary>
    internal void NotifyExpandabilityChanged()
    {
        OnPropertyChanged(nameof(ExpanderVisibility));
        OnPropertyChanged(nameof(ChevronGlyph));
    }
}
