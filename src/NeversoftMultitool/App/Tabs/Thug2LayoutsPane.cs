// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Records;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Records;
using Slfx77.Multitool.WinUI.Workspaces;
using Windows.UI;
using WinRT;

namespace NeversoftMultitool;

/// <summary>THUG2 menus on Shared's document layout: the menus by file, a menu as a schematic or as its authored items, and the declaration beside it.</summary>
/// <remarks>The schematic projects the authored conditions for the chosen platform and mode; it does not run the game's scripts.</remarks>
[GeneratedWinRTExposedType]
internal sealed partial class Thug2LayoutsPane : UserControl, IDisposable
{
    private const string Menus = "menus", PreviewView = "preview", ItemsView = "items";
    private static readonly string[] Platforms = ["PC", "PS2", "Xbox", "GameCube"];
    private static readonly (string Key, string Code)[] Modes =
    [
        ("SingleSession", "is_singlesession"), ("Career", "is_career"), ("Classic", "is_classic"),
        ("CreateGoals", "is_creategoals"), ("GoalAttack", "is_goal_attack"), ("Lobby", "is_lobby")
    ];
    private static readonly Color MenuText = Color.FromArgb(255, 255, 255, 255);
    private readonly LocalizationController _localization;
    private readonly DocumentWorkspace _view;
    private readonly ListView _items = new();
    private readonly StackPanel _drawing = new()
    {
        Spacing = 6, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly ScrollViewer _preview;
    private readonly RecordView _detail = new();
    private readonly ComboBox _platform = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _mode = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _net = new(), _split = new(), _demo = new(), _hidden = new(), _outlines = new();
    private readonly StackPanel _why = new() { Spacing = WorkspaceMetrics.Gap };
    private readonly StackPanel _conditions = new();
    private PanelSection _whySection;
    private IReadOnlyList<Thug2MenuLayout> _layouts = [];
    private Thug2MenuLayout? _shown;
    private bool _selecting;

    internal event EventHandler<RecordLinkInvokedEventArgs>? SourceLinkInvoked;

    internal Thug2LayoutsPane(LocalizationController localization)
    {
        _localization = localization;
        _detail.Initialize(localization);
        // The menu's own backdrop, not window chrome, so it keeps the game's colour in both themes.
        _preview = new ScrollViewer
        {
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 32, 42, 50)),
                Padding = new Thickness(48, 32, 48, 32),
                MinHeight = 320,
                Child = _drawing
            }
        };
        _whySection = WhySection();
        _view = new DocumentWorkspace(localization, new DocumentWorkspaceParts
        {
            ListTitleKey = "GameData.Layouts.Menus",
            Kinds = [new WorkspaceEntryKind(Menus, "GameData.Layouts.Menus", "GameData.Layouts.FindMenus", "GameData.Layouts.CountMenus")],
            Views = [new WorkspaceChoice(PreviewView, "GameData.Layouts.Preview"), new WorkspaceChoice(ItemsView, "GameData.Layouts.Items")],
            Stage = new Grid { Children = { _preview, _items } },
            Pages =
            [
                new WorkspacePage("Details", "GameData.Layouts.Details", _detail),
                new WorkspacePage("Conditions", "GameData.Layouts.Conditions", new ScrollViewer { Content = ConditionsPage() })
            ]
        }, "Layouts.Thug2");
        Content = _view;
        AutomationProperties.SetAutomationId(_items, "Layouts.Thug2.Items");
        localization.Bind(_items, AutomationProperties.NameProperty, "GameData.Layouts.Items");
        _view.List.SelectionChanged += (_, _) => ShowMenu();
        _view.ViewChanged += (_, _) => ShowMenu();
        _items.SelectionChanged += (_, _) =>
        {
            if (!_selecting)
            {
                MarkDrawnItem();
                RefreshDetail();
            }
        };
        _detail.LinkInvoked += OnLinkInvoked;
        _platform.SelectionChanged += (_, _) => ShowMenu();
        _mode.SelectionChanged += (_, _) => ShowMenu();
        foreach (var flag in new[] { _net, _split, _demo, _hidden, _outlines })
        {
            flag.Checked += (_, _) => ShowMenu();
            flag.Unchecked += (_, _) => ShowMenu();
        }
    }

    internal void SetCatalog(Thug2MenuLayoutCatalog catalog)
    {
        _layouts = catalog.Menus;
        _shown = null;
        _platform.SelectedIndex = catalog.IsPc ? 0 : Math.Max(0, _platform.SelectedIndex);
        _view.List.SetEntries(Entries());
        _view.List.Selected = _view.List.Shown.FirstOrDefault();
        ShowMenu();
    }

    internal void RefreshLanguage()
    {
        var selected = _view.List.Selected?.Id;
        _view.List.SetEntries(Entries());
        _view.List.Selected = _view.List.Shown.FirstOrDefault(entry => entry.Id == selected) ?? _view.List.Shown.FirstOrDefault();
        NameModes();
        var index = _conditions.Children.IndexOf(_whySection);
        _whySection.Items.Clear();
        _whySection = WhySection();
        _conditions.Children[index] = _whySection;
        _shown = null;
        ShowMenu();
    }

    public void Dispose() => _view.Dispose();

    // The menus under their files in name order; a file keeps its menus in the order it builds them.
    private WorkspaceEntry[] Entries() =>
        [.. _layouts.Select(Entry).OrderBy(static entry => entry.Group, StringComparer.OrdinalIgnoreCase)];

    private WorkspaceEntry Entry(Thug2MenuLayout layout, int index) =>
        new(index.ToString(System.Globalization.CultureInfo.InvariantCulture), MenuName(layout), layout.Script, Menus)
        {
            Group = Path.GetFileName(layout.Source.Path)
        };

    private Thug2MenuLayout? Selected =>
        _view.List.Selected is { } entry && int.TryParse(entry.Id, out var index) && index < _layouts.Count ? _layouts[index] : null;

    private StackPanel ConditionsPage()
    {
        foreach (var platform in Platforms)
        {
            _platform.Items.Add(platform);
        }
        _platform.SelectedIndex = 0;
        NameModes();
        _mode.SelectedIndex = 0;
        _localization.Bind(_platform, ComboBox.HeaderProperty, "GameData.Layouts.ShowAs");
        _localization.Bind(_mode, ComboBox.HeaderProperty, "GameData.Layouts.GameMode");
        AutomationProperties.SetAutomationId(_platform, "Layouts.Thug2.Platform");
        AutomationProperties.SetAutomationId(_mode, "Layouts.Thug2.Mode");
        foreach (var (flag, key) in new[] { (_net, "NetGame"), (_split, "SplitScreen"), (_demo, "DemoBuild"), (_hidden, "ShowHidden"), (_outlines, "Outlines") })
        {
            _localization.Bind(flag, ContentControl.ContentProperty, "GameData.Layouts." + key);
            AutomationProperties.SetAutomationId(flag, "Layouts.Thug2." + key);
        }
        _conditions.Children.Add(PanelSection.Untitled(_platform, _mode, _net, _split, _demo));
        _conditions.Children.Add(PanelSection.Untitled(_hidden, _outlines));
        _conditions.Children.Add(_whySection);
        return _conditions;
    }

    private PanelSection WhySection() => new(Label("WhyShown"), true, false, _why);

    private void NameModes()
    {
        var chosen = Math.Max(0, _mode.SelectedIndex);
        _mode.Items.Clear();
        foreach (var (key, _) in Modes)
        {
            _mode.Items.Add(Label("Mode." + key));
        }
        _mode.SelectedIndex = chosen;
    }

    private Thug2MenuConditions Conditions() => new(Platforms[Math.Max(0, _platform.SelectedIndex)], Modes[Math.Max(0, _mode.SelectedIndex)].Code,
        _net.IsChecked == true, _split.IsChecked == true, _demo.IsChecked == true);

    private void ShowMenu()
    {
        var menu = Selected;
        if (!ReferenceEquals(_shown, menu))
        {
            _shown = menu;
            _selecting = true;
            _items.Items.Clear();
            foreach (var call in menu?.Items ?? [])
            {
                _items.Items.Add(new ListViewItem { Content = new TextBlock { Text = Caption(call), TextWrapping = TextWrapping.Wrap }, Tag = call });
            }
            _selecting = false;
            _preview.ChangeView(null, 0, null, true);
        }
        var preview = _view.SelectedView != ItemsView;
        _preview.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        _items.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        _drawing.Children.Clear();
        _why.Children.Clear();
        if (menu is null)
        {
            _view.ShowName(Label("Menu"));
            _view.Status = string.Empty;
            RefreshDetail();
            return;
        }
        _view.ShowName(MenuName(menu), menu.Script);
        if (preview)
        {
            Draw(menu);
        }
        else
        {
            _view.Status = string.Format(_localization.Language.Culture, Label(menu.Items.Count == 1 ? "Declarations.One" : "Declarations"), menu.Items.Count);
        }
        RefreshDetail();
    }

    // The schematic: the menu's title and every item whose conditions hold, as the classic round bars.
    private void Draw(Thug2MenuLayout menu)
    {
        var conditions = Conditions();
        var title = menu.Headers.FirstOrDefault(row => conditions.Matches(row) == true)?.Caption;
        _drawing.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(title) || title[0] == '<' ? MenuName(menu) : title,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            FontSize = 24,
            Foreground = new SolidColorBrush(MenuText),
            Margin = new Thickness(0, 0, 0, 10)
        });
        int shown = 0, unknown = 0;
        foreach (var call in menu.Items)
        {
            var result = conditions.Matches(call);
            if (result == true)
            {
                shown++;
                _why.Children.Add(PanelRow.Fact(Caption(call), call.Conditions.Count == 0 ? Label("Unconditional") : string.Join(Environment.NewLine, call.Conditions)));
            }
            else
            {
                if (result is null)
                {
                    unknown++;
                }
                if (_hidden.IsChecked != true)
                {
                    continue;
                }
            }
            _drawing.Children.Add(Bar(call, result));
        }
        if (shown == 0 && _hidden.IsChecked != true)
        {
            _drawing.Children.Add(new TextBlock { Text = Label("NoItems"), Foreground = new SolidColorBrush(MenuText) });
        }
        _view.Status = unknown == 0
            ? string.Format(_localization.Language.Culture, Label("Schematic"), shown, menu.Items.Count)
            : string.Format(_localization.Language.Culture, Label("SchematicUnknown"), shown, menu.Items.Count, unknown);
        MarkDrawnItem();
    }

    private ToggleButton Bar(Thug2MenuCall call, bool? result)
    {
        var name = Caption(call);
        var label = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap };
        var bar = new ToggleButton
        {
            Tag = call,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 36,
            FontSize = 15,
            Padding = new Thickness(14, 6, 14, 6)
        };
        if (result == true)
        {
            bar.Content = label;
            AutomationProperties.SetName(bar, name);
        }
        else
        {
            var reason = Label(result == false ? "ConditionFalse" : "StateUnknown");
            bar.Content = new StackPanel { Children = { label, new TextBlock { Text = reason, Style = (Style)Application.Current.Resources["ExploreMetadataStyle"] } } };
            AutomationProperties.SetName(bar, name + ", " + reason);
        }
        if (_outlines.IsChecked == true)
        {
            bar.BorderThickness = new Thickness(1);
            bar.BorderBrush = new SolidColorBrush(MenuText);
        }
        bar.Click += (_, _) => _items.SelectedItem = _items.Items.OfType<ListViewItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, call));
        return bar;
    }

    private void MarkDrawnItem()
    {
        var call = (_items.SelectedItem as ListViewItem)?.Tag;
        foreach (var bar in _drawing.Children.OfType<ToggleButton>())
        {
            bar.IsChecked = call is not null && ReferenceEquals(bar.Tag, call);
        }
    }

    private void RefreshDetail()
    {
        if (Selected is not { } layout)
        {
            _detail.Show(null);
            return;
        }

        var sections = new List<RecordSection>
        {
            new(Label("Source"),
            [
                new RecordField(Label("File"), layout.Source.Path) { LinkTarget = layout.Source },
                new RecordField(Label("Script"), layout.Script)
            ])
        };
        string title;
        if (_items.SelectedItem is ListViewItem { Tag: Thug2MenuCall call })
        {
            title = Caption(call);
            var section = CallSection(layout, call);
            sections.Add(section with { Fields = [new RecordField(Label("InPreview"), InPreview(layout, call)), .. section.Fields] });
        }
        else
        {
            title = MenuName(layout);
            sections.AddRange(layout.Headers.Select(header => CallSection(layout, header)));
        }

        _detail.Show(new RecordDocument(title, null, sections));
    }

    private string InPreview(Thug2MenuLayout layout, Thug2MenuCall call)
    {
        var conditions = Conditions();
        var shown = layout.Items.Where(row => conditions.Matches(row) == true).ToList();
        var index = shown.IndexOf(call);
        return index >= 0
            ? string.Format(_localization.Language.Culture, Label("ItemOf"), index + 1, shown.Count)
            : Label(conditions.Matches(call) == false ? "ConditionFalse" : "StateUnknown");
    }

    private RecordSection CallSection(Thug2MenuLayout layout, Thug2MenuCall call)
    {
        var fields = new List<RecordField>();
        Add(fields, "ItemId", call.Id);
        Add(fields, "Position", call.Position);
        Add(fields, "Size", call.Size);
        Add(fields, "Choose", call.ChooseScript, FindTarget(layout, call.ChooseScript));
        Add(fields, "Back", call.BackScript, FindTarget(layout, call.BackScript));
        Add(fields, "Callback", call.Callback, FindTarget(layout, call.Callback));
        foreach (var condition in call.Conditions)
        {
            fields.Add(new RecordField(Label("Condition"), condition));
        }

        return new RecordSection(call.Caption ?? call.Command, fields);
    }

    private Thug2MenuLayout? FindTarget(Thug2MenuLayout from, string? script)
    {
        if (script is null)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(from.Source.Path);
        return _layouts.Where(layout => string.Equals(layout.Script, script, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetDirectoryName(layout.Source.Path), directory, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray() is [var unique] ? unique : null;
    }

    private void Add(List<RecordField> fields, string label, string? value, Thug2MenuLayout? target = null)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields.Add(new RecordField(Label(label), value) { LinkTarget = target });
        }
    }

    private string Label(string label) => _localization.Language.Catalog.GetString("GameData.Layouts." + label);

    private string MenuName(Thug2MenuLayout layout)
    {
        var authored = layout.Headers.Select(static header => header.Caption)
            .FirstOrDefault(static caption => caption is { Length: > 0 } && caption[0] != '<');
        return authored ?? (layout.Script switch
        {
            "create_pause_menu" => Label("Pause"),
            "create_controller_config_menu" => Label("ControllerSetup"),
            _ => layout.Script
        });
    }

    private static string Caption(Thug2MenuCall call) => call.Caption ?? call.Id ?? call.Command;

    private void OnLinkInvoked(object? sender, RecordLinkInvokedEventArgs args)
    {
        if (args.LinkTarget is AssetReference)
        {
            SourceLinkInvoked?.Invoke(this, args);
        }
        else if (args.LinkTarget is Thug2MenuLayout target && _layouts.ToList().IndexOf(target) is var index and >= 0)
        {
            var id = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _view.List.SearchText = string.Empty;
            _view.List.Selected = _view.List.Shown.FirstOrDefault(entry => entry.Id == id);
        }
    }
}
