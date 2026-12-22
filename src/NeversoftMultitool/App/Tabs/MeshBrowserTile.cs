using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Documents;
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
    /// <param name="levelTitle">Whether the title is <see cref="LevelLabel" />, the level's own name, as Levels shows it.</param>
    [SetsRequiredMembers]
    internal MeshBrowserTile(MeshFileEntry entry, IStringCatalog catalog, bool levelTitle = false)
    {
        Reference = entry;
        DisplayName = entry.PsxSkater?.Name ?? PsxLevelTitle(entry) ?? entry.BrowserName ?? entry.FileName;
        if (levelTitle)
        {
            DisplayName = LevelLabel;
        }
        if (entry is { IsZodiacRider: true, ZodiacOutfitIndex: > 0 })
        {
            DisplayNameText = DocumentText.Resource("Models.Zodiac.Outfit", entry.ZodiacOutfitIndex);
        }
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
    /// <summary>
    ///     The game name for registered parks and outfits, a named PlayStation level with its file in brackets, or the
    ///     source-relative path.
    /// </summary>
    public string RelativePath => Entry.IsZodiacRider ? DisplayName :
        PsxLevelTitle(Entry) ?? Entry.Thps3Ps2Park?.Name ?? Entry.Thps4PcPark?.Name ?? Entry.ThugPs2Park?.Name ??
        Entry.Thug2XbxPark?.Name ?? Entry.PspRemixPark?.Name ?? Entry.PsxSkater?.Name ?? Entry.RelativePath;
    /// <summary>The name the game gives a level or park, as the Levels list shows it, or else its file name.</summary>
    public string LevelLabel => Entry.IsGbcLevel || IsNgageArchiveLevel ? DisplayName :
        Entry.ThpsPsxLevel?.Name ?? Entry.PsxLevelName?.Name ?? Entry.Thps3Ps2Park?.Name ?? Entry.Thps4PcPark?.Name ??
        Entry.ThugPs2Park?.Name ?? Entry.Thug2XbxPark?.Name ?? Entry.PspRemixPark?.Name ?? Entry.FileName;

    /// <summary>Whether the Levels list has a name for this level other than its file name.</summary>
    public bool HasLevelName => !string.Equals(LevelLabel, Entry.FileName, StringComparison.Ordinal);

    private bool IsNgageArchiveLevel =>
        Entry is { IsPsx: true, Source: ArchiveAssetSource { Backend.Type: ArchiveAssetType.Dtrz } archive } &&
        NgageLevelCatalog.IsArchiveName(Path.GetFileName(archive.Backend.ArchivePath));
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
    /// <summary>The park location or scene identifier distinguishes authored entries below their artwork.</summary>
    public override string Caption => Entry.ThpsPsxLevel?.Location ?? Entry.Thps3Ps2Park?.LevelStem ?? Entry.Thps4PcPark?.LevelStem ??
                                      Entry.ThugPs2Park?.LevelStem ?? Entry.Thug2XbxPark?.LevelStem ?? Entry.PspRemixPark?.LevelStem ?? FormatDisplay;
    /// <summary>List fallback metadata without replacing the authored table columns.</summary>
    public override string ListCaption => Entry.PspRemixPark is { } remix ? remix.LevelStem : string.Join(" · ",
        Entry.Thps3Ps2Park?.LevelStem ?? Entry.Thps4PcPark?.LevelStem ?? Entry.ThugPs2Park?.LevelStem ?? Entry.Thug2XbxPark?.LevelStem ?? FormatDisplay,
        ObjectsDisplay, MeshesDisplay, TrianglesDisplay);
    /// <summary>The existing conversion state shown independently of thumbnail preparation.</summary>
    public override string Badge => StatusDisplay;
    /// <summary>The shared model placeholder remains visible for unsupported synthetic rows.</summary>
    public override string NoArtworkGlyph => "\uE7F4";
    /// <summary>Shows the original source path once without repeating the visible columns.</summary>
    public override string Metadata => FilePath;

    /// <summary>Updates existing captions without changing artwork, checks, or source identity.</summary>
    /// <param name="catalog">The current window catalog.</param>
    internal void UpdateLanguage(IStringCatalog catalog)
    {
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
        RefreshMetadata(catalog);
        if (Entry.ZodiacOutfitIndex > 0)
        {
            OnPropertyChanged(nameof(RelativePath));
        }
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

    /// <summary>Shows a PlayStation level the game names as "In-game name (file name)".</summary>
    /// <param name="entry">The original model or level row.</param>
    /// <returns>The label, or null when no executable names this row.</returns>
    private static string? PsxLevelTitle(MeshFileEntry entry) =>
        (entry.ThpsPsxLevel?.Name ?? entry.PsxLevelName?.Name) is { } name
            ? PsxLevelName.Title(name, entry.FileName)
            : null;

    /// <summary>Rejects pending artwork and detaches original-row observers before source retirement.</summary>
    public void Dispose()
    {
        IsRealized = false;
        Entry.PropertyChanged -= OnEntryChanged;
        ClearExportCheck();
        Reset();
    }
}
