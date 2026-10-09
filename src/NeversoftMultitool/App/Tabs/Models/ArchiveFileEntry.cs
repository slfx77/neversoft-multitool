using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool;

/// <summary>Preserves one original archive listing row while resolving status through its injected display catalog.</summary>
public class ArchiveFileEntry : BaseFileEntry
{
    private IStringCatalog _catalog;

    /// <summary>Captures the owning pane's catalog without acquiring a window or changing source identity.</summary>
    /// <param name="catalog">The current application display strings, refreshed in place when the language changes.</param>
    public ArchiveFileEntry(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    public required string FileName { get; init; }

    /// <summary>Directory portion of the entry's path inside the archive.</summary>
    public string Folder { get; init; } = "";

    public long Size { get; init; }

    /// <summary>The current display language's existing extraction-in-progress caption.</summary>
    protected override string ProcessingVerb => _catalog.GetString("ArchiveBrowser.StatusProcessing");

    /// <summary>Resolves the existing extraction states without translating machine fields or changing their values.</summary>
    public override string StatusDisplay => Status switch
    {
        ExtractionStatus.Processing => ProcessingVerb,
        ExtractionStatus.Done => _catalog.GetString("ArchiveBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("ArchiveBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("ArchiveBrowser.StatusSkipped"),
        _ => string.Empty
    };

    /// <summary>Refreshes the status binding on this same row without changing its extraction state.</summary>
    /// <param name="catalog">The owning pane's newly selected application display catalog.</param>
    public void RefreshLanguage(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
    }

    public string SizeDisplay
    {
        get
        {
            if (Size < 1024)
            {
                return $"{Size} B";
            }

            if (Size < 1024 * 1024)
            {
                return $"{Size / 1024.0:F1} KB";
            }

            return $"{Size / (1024.0 * 1024.0):F1} MB";
        }
    }
}
