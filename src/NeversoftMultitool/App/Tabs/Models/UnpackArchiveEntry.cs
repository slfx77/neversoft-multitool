using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool;

/// <summary>Preserves an original recursive archive result while resolving its status through the pane's catalog.</summary>
public class UnpackArchiveEntry : BaseFileEntry
{
    private IStringCatalog _catalog;

    /// <summary>Borrows the pane's display catalog without acquiring a window or changing archive identity.</summary>
    /// <param name="catalog">The current application strings, refreshed on the same row when the language changes.</param>
    /// <exception cref="ArgumentNullException">The display catalog is null.</exception>
    public UnpackArchiveEntry(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    /// <summary>Gets the original physical archive path used for input and row identity.</summary>
    public required string FilePath { get; init; }

    /// <summary>Gets the original relative path displayed beneath the selected unpack root.</summary>
    public required string RelativePath { get; init; }

    /// <summary>Gets the original archive-format identifier without display-language translation.</summary>
    public required string ArchiveType { get; init; }

    /// <summary>Gets the original recursive extraction pass.</summary>
    public int Pass { get; init; }

    /// <summary>Gets or sets the original extraction diagnostic without translating its source data.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Gets the current display language's extraction-in-progress caption.</summary>
    protected override string ProcessingVerb => _catalog.GetString("ArchiveBrowser.StatusProcessing");

    /// <summary>Resolves the existing extraction state without modifying machine fields or the state itself.</summary>
    public override string StatusDisplay => Status switch
    {
        ExtractionStatus.Processing => ProcessingVerb,
        ExtractionStatus.Done => _catalog.GetString("ArchiveBrowser.StatusDone"),
        ExtractionStatus.Error => _catalog.GetString("ArchiveBrowser.StatusError"),
        ExtractionStatus.Skipped => _catalog.GetString("ArchiveBrowser.StatusSkipped"),
        _ => string.Empty
    };

    /// <summary>Refreshes this row's status binding without replacing the row or changing its extraction state.</summary>
    /// <param name="catalog">The owning pane's newly selected display catalog.</param>
    /// <exception cref="ArgumentNullException">The replacement catalog is null.</exception>
    public void RefreshLanguage(IStringCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        OnPropertyChanged(nameof(StatusDisplay));
    }
}
