using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool;

/// <summary>Keeps exact bitmap conversion checks in Shared independently of native preview focus and filtering.</summary>
internal sealed class BitmapBrowserCheckSelection
{
    private readonly AssetSelectionCatalog<RleFileEntry, RleFileEntry> _catalog;

    /// <summary>Registers the scanner's exact source occurrences without resolving or reopening their paths.</summary>
    internal BitmapBrowserCheckSelection(BrowserSnapshot snapshot, IReadOnlyList<RleFileEntry> entries)
    {
        if (entries.Any(static entry => entry.Reference is null))
        {
            throw new ArgumentException("Bitmap browser rows require their original source occurrence.", nameof(entries));
        }
        _catalog = new AssetSelectionCatalog<RleFileEntry, RleFileEntry>(snapshot, entries,
            entry => entry.Reference!.Path,
            entry => [new KeyValuePair<RleFileEntry, AssetReference>(entry, entry.Reference!)]);
    }

    /// <summary>Counts selected source occurrences independently of the current visible projection.</summary>
    internal int Count => _catalog.SelectedCount;
    /// <summary>Rejects foreign row handles before reading an original occurrence's conversion check.</summary>
    internal bool IsChecked(RleFileEntry entry) => _catalog.Contains(entry, entry) && _catalog.IsChecked(entry, entry);
    /// <summary>Changes one exact occurrence without selecting other archive entries that share its path.</summary>
    internal void SetChecked(RleFileEntry entry, bool value) => _catalog.SetChecked(entry, entry, value);
    /// <summary>Validates and checks a visible batch once while retaining checks for hidden occurrences.</summary>
    internal void Check(IEnumerable<RleFileEntry> entries) => _catalog.SetChecked(entries.Select(entry => (entry, entry)), true);
    /// <summary>Removes all conversion checks without changing preview selection.</summary>
    internal void Clear() => _catalog.Clear();
    /// <summary>Returns Shared's immutable selection capture containing the original decoder inputs.</summary>
    internal IReadOnlyList<RleFileEntry> Capture() => _catalog.CaptureSelected();
}
