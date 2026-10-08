using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool;

public class RleFileEntry : BaseFileEntry
{
    private int _detectedWidth = 512;
    private int? _widthOverride;
    private string _conversionError = "";

    public required string FileName { get; init; }
    public required AssetSource Source { get; init; }

    /// <summary>Exact source and occurrence identity captured by the window-owned scan.</summary>
    public AssetReference? Reference { get; init; }

    /// <summary>Per-input conversion failure, retained for accessible metadata without discarding successful outputs.</summary>
    public string ConversionError
    {
        get => _conversionError;
        set { _conversionError = value; OnPropertyChanged(); }
    }

    /// <summary>Display path relative to the browsed root ("archive.wad::frame.rle" for archive sources).</summary>
    public string RelativePath { get; init; } = "";

    /// <summary>Directory portion of the relative path, for the Folder column.</summary>
    public string FolderDisplay =>
        Path.GetDirectoryName(RelativePath.Replace("::", "/"))?.Replace('\\', '/') ?? "";

    protected override string ProcessingVerb => "Converting...";

    public int DetectedWidth
    {
        get => _detectedWidth;
        set
        {
            _detectedWidth = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EffectiveWidth));
            OnPropertyChanged(nameof(WidthDisplay));
        }
    }

    public int? WidthOverride
    {
        get => _widthOverride;
        set
        {
            _widthOverride = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EffectiveWidth));
            OnPropertyChanged(nameof(WidthDisplay));
        }
    }

    public int EffectiveWidth => _widthOverride ?? _detectedWidth;

    public string WidthDisplay => _widthOverride.HasValue ? $"{_widthOverride}*" : $"{_detectedWidth}";
}
