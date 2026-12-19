// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The Files type filter with the person's choices kept across levels. Shared's selection forgets a type that a
///     level lacks and selects it again when it returns; this keeps every type the person turned off, and turns it
///     off again whenever a level lists it, until the source changes.
/// </summary>
/// <remarks>Use on the presentation's thread, like the selection it owns.</remarks>
internal sealed class BrowseTypeChoices
{
    private readonly HashSet<string> _hiddenFiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenModels = new(StringComparer.Ordinal);
    private IReadOnlyList<BrowserTypeFilterOption> _available = [];
    private bool _modelsOnly;
    private bool _showMembers;
    private bool _replacing;

    private HashSet<string> HiddenTypes => _modelsOnly ? _hiddenModels : _hiddenFiles;

    /// <summary>Starts with no options and no choices.</summary>
    public BrowseTypeChoices()
    {
        Selection.Changed += OnSelectionChanged;
    }

    /// <summary>The selection the type filter control shows and changes.</summary>
    public BrowserTypeFilterSelection Selection { get; } = new();

    /// <summary>The types the person turned off, including those the shown level does not list.</summary>
    public IReadOnlySet<string> Hidden => HiddenTypes;

    /// <summary>Only the members of a model or level can bypass the Models filter, not standalone texture banks.</summary>
    public static bool IsModelContainer(BrowseNode? level) =>
        level is { Kind: BrowseNodeKind.Container } && (level.Media & FilesThumbnailLanes.Models) != 0;

    /// <summary>Switches the results scope without overwriting the other view's filter choices.</summary>
    /// <param name="modelsOnly">True for the Models view, false for ordinary Files.</param>
    /// <param name="level">The location being listed, which may be a model opened to its textures.</param>
    public void SelectModels(bool modelsOnly, BrowseNode? level = null)
    {
        var showMembers = modelsOnly && IsModelContainer(level);
        if (_modelsOnly != modelsOnly || _showMembers != showMembers)
        {
            _modelsOnly = modelsOnly;
            _showMembers = showMembers;
            ReplaceOptions(_available);
        }
    }

    /// <summary>Captures an order's file types and independent choice to show navigable folders.</summary>
    /// <param name="includeFolders">Whether the user wants folder rows.</param>
    /// <returns>Null when unrestricted, otherwise the type IDs to match against each row.</returns>
    public IReadOnlySet<string>? ShownTypes(bool includeFolders)
    {
        if (!_modelsOnly && Selection.AllSelected == true && includeFolders)
        {
            return null;
        }

        var shown = new HashSet<string>(Selection.SelectedIds, StringComparer.Ordinal);
        if (includeFolders)
        {
            shown.Add(BrowseTypeIds.Folder);
        }
        else
        {
            shown.Remove(BrowseTypeIds.Folder);
        }

        return shown;
    }

    /// <summary>Whether rows of a type are shown.</summary>
    /// <param name="id">A type id from <see cref="BrowseTypeIds" />.</param>
    /// <returns>True when the type is a current option and selected.</returns>
    /// <exception cref="ArgumentException">The id is null or blank.</exception>
    public bool IsSelected(string id) => Selection.IsSelected(id);

    /// <summary>Shows a new level's census: new types are selected unless the person turned them off before.</summary>
    /// <param name="options">The level's type options.</param>
    /// <exception cref="ArgumentNullException">The options are null.</exception>
    /// <exception cref="ArgumentException">Two options share an id.</exception>
    public void ReplaceOptions(IReadOnlyList<BrowserTypeFilterOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _available = options;
        if (_modelsOnly && !_showMembers)
        {
            options = [.. options.Where(static option => option.Id is BrowseTypeIds.Model or BrowseTypeIds.Level)];
        }
        _replacing = true;
        try
        {
            Selection.ReplaceOptions(options);
            foreach (var option in options)
            {
                Selection.SetSelected(option.Id, !HiddenTypes.Contains(option.Id));
            }
        }
        finally
        {
            _replacing = false;
        }
    }

    /// <summary>Forgets the options and the person's choices, for a new source.</summary>
    public void Clear()
    {
        _hiddenFiles.Clear();
        _hiddenModels.Clear();
        ReplaceOptions([]);
    }

    /// <summary>Records the person's change of the shown options; changes made by a replacement are not choices.</summary>
    /// <param name="sender">The selection.</param>
    /// <param name="args">Unused.</param>
    private void OnSelectionChanged(object? sender, EventArgs args)
    {
        if (_replacing)
        {
            return;
        }

        foreach (var option in Selection.Options)
        {
            if (Selection.IsSelected(option.Id))
            {
                HiddenTypes.Remove(option.Id);
            }
            else
            {
                HiddenTypes.Add(option.Id);
            }
        }
    }
}
