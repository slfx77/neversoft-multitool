using System.Globalization;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool;

/// <summary>Adapts whole-container extraction checks to the shared occurrence selection rules.</summary>
/// <remarks>Selection paths are private per-scan keys; exports use the captured original entries, never these paths.</remarks>
internal sealed class TextureBrowserCheckSelection
{
    private readonly AssetSelectionCatalog<PsxFileEntry, PsxFileEntry> _catalog;

    /// <summary>Registers scan-order handles under private paths without resolving or reopening any source.</summary>
    internal TextureBrowserCheckSelection(BrowserSnapshot snapshot, IReadOnlyList<PsxFileEntry> entries)
    {
        var paths = new Dictionary<PsxFileEntry, string>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < entries.Count; index++)
        {
            paths.Add(entries[index], AssetPath.Normalize(Path.Combine("containers", index.ToString("D8", CultureInfo.InvariantCulture))));
        }
        _catalog = new AssetSelectionCatalog<PsxFileEntry, PsxFileEntry>(snapshot, entries,
            entry => paths[entry], entry =>
                [new KeyValuePair<PsxFileEntry, AssetReference>(entry,
                    new AssetReference(snapshot.Source.Id, AssetPath.Normalize(Path.Combine(paths[entry], "input"))))]);
    }

    /// <summary>The deduplicated number of checked original containers.</summary>
    internal int Count => _catalog.SelectedCount;
    /// <summary>Rejects stale handles before reading the source's authoritative check.</summary>
    internal bool IsChecked(PsxFileEntry entry) => _catalog.Contains(entry, entry) && _catalog.IsChecked(entry, entry);
    /// <summary>Changes one original container without touching native preview selection.</summary>
    internal void SetChecked(PsxFileEntry entry, bool value) => _catalog.SetChecked(entry, value);
    /// <summary>Removes all source checks, including currently hidden containers.</summary>
    internal void Clear() => _catalog.Clear();
    /// <summary>Returns the shared immutable capture for actual extraction dispatch.</summary>
    internal IReadOnlyList<PsxFileEntry> Capture() => _catalog.CaptureSelected();
}
