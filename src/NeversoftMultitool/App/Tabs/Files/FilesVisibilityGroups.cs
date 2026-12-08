// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The visibility groups of the shown file in the Files Display tab, listed and switched as the Models view's
///     Display Settings list them (<see cref="MeshConverterTabVisibilitySections" />): a check box per source-authored
///     group, in sections, where checking one choice of a set clears its siblings.
/// </summary>
/// <remarks>
///     Use on the UI thread. Until the Models view adopts this list (design step 10), its own list in
///     MeshConverterTab.xaml.cs stays as it is; both build their sections with the same class.
/// </remarks>
internal sealed class FilesVisibilityGroups : IDisposable
{
    /// <summary>
    ///     The catalogue key of each section header the Models view's list uses (its texts, in
    ///     <see cref="MeshConverterTabVisibilitySections" />), so the Files list shows them in the window's language.
    /// </summary>
    private static readonly Dictionary<string, string> SectionKeys = new(StringComparer.Ordinal)
    {
        ["Level areas / room streaming"] = "Files.Display.VisibilitySection.LevelAreas",
        ["Individual objects / props"] = "Files.Display.VisibilitySection.Props",
        ["Alternate geometry"] = "Files.Display.VisibilitySection.AlternateGeometry",
        ["Menu models"] = "Files.Display.VisibilitySection.MenuModels",
        ["Parts the game hides"] = "Files.Display.VisibilitySection.HiddenParts",
        ["Other"] = "Files.Display.VisibilitySection.Other"
    };

    private readonly StackPanel _list;
    private readonly Dictionary<string, bool> _overrides = new(StringComparer.Ordinal);
    private readonly TextBlock _status;
    private bool _disposed;
    private MeshFileEntry? _entry;
    private LocalizationController? _localization;

    /// <summary>Attaches the caption and the list.</summary>
    /// <param name="status">The caption above the list.</param>
    /// <param name="list">The panel that holds the section headers and the check boxes.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesVisibilityGroups(TextBlock status, StackPanel list)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(list);
        _status = status;
        _list = list;
    }

    /// <summary>Raised after the person switched a group of the shown file and a group's state changed.</summary>
    internal event EventHandler<MeshFileEntry>? Changed;

    /// <summary>Uses the window's language for the caption.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        _localization = localization;
        Caption(_entry is null ? "UI.SelectAMeshToInspectItsVisibilityGroups" : "Models.VisibilityGroups.Loading");
    }

    /// <summary>Empties the list for a file whose preview is being prepared, or for none.</summary>
    /// <param name="entry">The file's Models row, or null.</param>
    internal void Reset(MeshFileEntry? entry)
    {
        if (_disposed)
        {
            return;
        }

        _entry = entry;
        _overrides.Clear();
        ClearList();
        Caption(entry is null ? "UI.SelectAMeshToInspectItsVisibilityGroups" : "Models.VisibilityGroups.Loading");
    }

    /// <summary>Lists the groups a prepared preview of the shown file reported, with their current states.</summary>
    /// <param name="entry">The file's Models row; another file's groups are ignored.</param>
    /// <param name="groups">The groups, or null when the preview reported none: the list stays and says so.</param>
    internal void Apply(MeshFileEntry entry, IReadOnlyList<ModelVisibilityGroup>? groups)
    {
        if (_disposed || !ReferenceEquals(_entry, entry))
        {
            return;
        }

        if (groups is null)
        {
            Caption("Models.VisibilityGroups.Unavailable");
            return;
        }

        _overrides.Clear();
        ClearList();
        foreach (var group in groups)
        {
            _overrides[group.Id] = group.IsEnabled;
        }

        foreach (var (header, sectionGroups) in MeshConverterTabVisibilitySections.Build(groups))
        {
            _list.Children.Add(CreateHeading(header));
            foreach (var group in sectionGroups)
            {
                _list.Children.Add(CreateToggle(group));
            }
        }

        Caption(groups.Count == 0 ? "Models.VisibilityGroups.Empty" : "Models.VisibilityGroups.Available");
    }

    /// <summary>A copy of the choices for the next preparation of a file.</summary>
    /// <param name="entry">The file's Models row.</param>
    /// <returns>The choices, or null when the file is not the shown one or has no groups.</returns>
    internal IReadOnlyDictionary<string, bool>? Snapshot(MeshFileEntry entry) =>
        ReferenceEquals(_entry, entry) && _overrides.Count > 0
            ? new Dictionary<string, bool>(_overrides, StringComparer.Ordinal)
            : null;

    /// <summary>Stops following the check boxes.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearList();
        _entry = null;
    }

    /// <summary>A section's heading, in the window's language.</summary>
    /// <param name="header">The section's header as the Models view's list names it.</param>
    /// <returns>The heading.</returns>
    private TextBlock CreateHeading(string header)
    {
        var heading = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Margin = new Thickness(0, 6, 0, 0)
        };
        if (SectionKeys.TryGetValue(header, out var key) && _localization is { } localization)
        {
            localization.Bind(heading, TextBlock.TextProperty, key);
        }
        else
        {
            // A section the Models view's list gained after this map was written keeps that list's own text.
            heading.Text = header;
        }

        return heading;
    }

    /// <summary>One group's check box: its source label, its state, its source reference as the tooltip.</summary>
    /// <param name="group">The group.</param>
    /// <returns>The check box, tagged with the group.</returns>
    private CheckBox CreateToggle(ModelVisibilityGroup group)
    {
        var toggle = new CheckBox
        {
            Content = group.Label,
            IsChecked = group.IsEnabled,
            MinWidth = 0,
            Tag = group
        };
        AutomationProperties.SetAutomationId(toggle, "Files.Display.VisibilityGroup." + group.Id);
        if (!string.IsNullOrWhiteSpace(group.SourceReference))
        {
            ToolTipService.SetToolTip(toggle, group.SourceReference);
        }

        toggle.Click += OnToggleClick;
        return toggle;
    }

    /// <summary>Applies a switched group to every box of its set and reports a change of state.</summary>
    /// <param name="sender">The check box.</param>
    /// <param name="args">Unused.</param>
    private void OnToggleClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || sender is not CheckBox { Tag: ModelVisibilityGroup group } toggle ||
            _entry is not { } entry)
        {
            return;
        }

        if (MeshConverterTabVisibilitySections.ApplyToggle(_list, group, toggle.IsChecked == true, _overrides))
        {
            Changed?.Invoke(this, entry);
        }
    }

    /// <summary>Removes the headers and check boxes.</summary>
    private void ClearList()
    {
        foreach (var toggle in _list.Children.OfType<CheckBox>())
        {
            toggle.Click -= OnToggleClick;
        }

        _list.Children.Clear();
    }

    /// <summary>Binds the caption in the window's live language.</summary>
    /// <param name="key">The catalogue key.</param>
    private void Caption(string key)
    {
        _localization?.Bind(_status, TextBlock.TextProperty, key);
    }
}
