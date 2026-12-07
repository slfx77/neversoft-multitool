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
    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);
    private bool _replacing;

    /// <summary>Starts with no options and no choices.</summary>
    public BrowseTypeChoices()
    {
        Selection.Changed += OnSelectionChanged;
    }

    /// <summary>The selection the type filter control shows and changes.</summary>
    public BrowserTypeFilterSelection Selection { get; } = new();

    /// <summary>The types the person turned off, including those the shown level does not list.</summary>
    public IReadOnlySet<string> Hidden => _hidden;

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
        _replacing = true;
        try
        {
            Selection.ReplaceOptions(options);
            foreach (var option in options)
            {
                if (_hidden.Contains(option.Id))
                {
                    Selection.SetSelected(option.Id, false);
                }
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
        _hidden.Clear();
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
                _hidden.Remove(option.Id);
            }
            else
            {
                _hidden.Add(option.Id);
            }
        }
    }
}
