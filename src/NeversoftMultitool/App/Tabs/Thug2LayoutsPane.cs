// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Records;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Records;
using WinRT;

namespace NeversoftMultitool;

/// <summary>Displays the authored item list and conditions of a THUG2 menu in native controls.</summary>
[GeneratedWinRTExposedType]
internal sealed partial class Thug2LayoutsPane : UserControl
{
    private readonly LocalizationController _localization;
    private readonly ComboBox _menu = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListView _items = new();
    private readonly RecordView _detail = new();
    private readonly Border _platformBadge;
    private IReadOnlyList<Thug2MenuLayout> _layouts = [];

    internal event EventHandler<RecordLinkInvokedEventArgs>? SourceLinkInvoked;

    internal Thug2LayoutsPane(LocalizationController localization)
    {
        _localization = localization;
        _detail.Initialize(localization);
        var game = new TextBlock
        {
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var platform = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        localization.Bind(game, TextBlock.TextProperty, "GameData.Layouts.Thug2");
        localization.Bind(platform, TextBlock.TextProperty, "GameData.Layouts.Pc");
        _platformBadge = new Border
        {
            Style = (Style)Application.Current.Resources["MultitoolCardBorderStyle"],
            Padding = new Thickness(8, 2, 8, 2),
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center,
            Child = platform
        };
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_platformBadge, 1);
        header.Children.Add(game);
        header.Children.Add(_platformBadge);

        var body = new Grid { ColumnSpacing = 12 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        var detailCard = new Border
        {
            Style = (Style)Application.Current.Resources["MultitoolCardBorderStyle"],
            Padding = new Thickness(10),
            Child = _detail
        };
        Grid.SetColumn(detailCard, 1);
        body.Children.Add(_items);
        body.Children.Add(detailCard);

        var page = new Grid { RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_menu, 1);
        Grid.SetRow(body, 2);
        page.Children.Add(header);
        page.Children.Add(_menu);
        page.Children.Add(body);
        Content = page;

        AutomationProperties.SetHeadingLevel(game, AutomationHeadingLevel.Level2);
        AutomationProperties.SetAutomationId(_menu, "Layouts.Thug2.Menu");
        AutomationProperties.SetAutomationId(_items, "Layouts.Thug2.Items");
        AutomationProperties.SetAutomationId(platform, "Layouts.Thug2.Platform");
        localization.Bind(_menu, AutomationProperties.NameProperty, "GameData.Layouts.Menu");
        localization.Bind(_items, AutomationProperties.NameProperty, "GameData.Layouts.Items");
        _menu.SelectionChanged += OnMenuChanged;
        _items.SelectionChanged += OnItemChanged;
        _detail.LinkInvoked += OnLinkInvoked;
    }

    internal void SetCatalog(Thug2MenuLayoutCatalog catalog)
    {
        _layouts = catalog.Menus;
        _platformBadge.Visibility = catalog.IsPc ? Visibility.Visible : Visibility.Collapsed;
        _menu.Items.Clear();
        _items.Items.Clear();
        _detail.Show(null);
        foreach (var layout in _layouts)
        {
            _menu.Items.Add(new ComboBoxItem { Content = MenuName(layout), Tag = layout });
        }

        if (_menu.Items.Count > 0)
        {
            _menu.SelectedIndex = 0;
        }
    }

    internal void RefreshLanguage()
    {
        foreach (var item in _menu.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is Thug2MenuLayout choice)
            {
                item.Content = MenuName(choice);
            }
        }

        RefreshDetail();
    }

    private void RefreshDetail()
    {
        if (_menu.SelectedItem is not ComboBoxItem { Tag: Thug2MenuLayout layout })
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
            sections.Add(CallSection(layout, call));
        }
        else
        {
            title = MenuName(layout);
            sections.AddRange(layout.Headers.Select(header => CallSection(layout, header)));
        }

        _detail.Show(new RecordDocument(title, null, sections));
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

    private void OnMenuChanged(object sender, SelectionChangedEventArgs args)
    {
        _items.Items.Clear();
        if (_menu.SelectedItem is ComboBoxItem { Tag: Thug2MenuLayout layout })
        {
            foreach (var call in layout.Items)
            {
                _items.Items.Add(new ListViewItem
                {
                    Content = new TextBlock { Text = Caption(call), TextWrapping = TextWrapping.Wrap },
                    Tag = call
                });
            }
        }

        RefreshDetail();
    }

    private void OnItemChanged(object sender, SelectionChangedEventArgs args) => RefreshDetail();

    private void OnLinkInvoked(object? sender, RecordLinkInvokedEventArgs args)
    {
        if (args.LinkTarget is AssetReference)
        {
            SourceLinkInvoked?.Invoke(this, args);
        }
        else if (args.LinkTarget is Thug2MenuLayout target &&
            _menu.Items.OfType<ComboBoxItem>().FirstOrDefault(item => ReferenceEquals(item.Tag, target)) is { } item)
        {
            _menu.SelectedItem = item;
            _menu.Focus(FocusState.Programmatic);
        }
    }
}
