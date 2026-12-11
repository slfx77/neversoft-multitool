// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.GameData;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Presentation.DataTabs;
using Slfx77.Multitool.Core.Records;
using Slfx77.Multitool.WinUI.Data;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Records;
using WinRT;

namespace NeversoftMultitool;

/// <summary>Hosts source-scoped records and layouts in Explore's Data destination.</summary>
[GeneratedWinRTExposedType]
internal sealed partial class GameDataTab : UserControl, IAsyncDisposable
{
    private readonly LocalizationController _localization;
    private readonly DataTabHost _tabs = new();
    private readonly OverviewView _overview = new();
    private readonly RecordBrowserView _records = new();
    private readonly TextBlock _recordGameTitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _recordPlatform = new();
    private readonly Grid _recordHeader = new() { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private readonly Thug2LayoutsPane _layouts;
    private BrowserSnapshot? _source;
    private IReadOnlyList<PsxGameRecordSource> _files = [];
    private PsxRecordAssetLinks? _assetLinks;
    private Func<BrowserSnapshot, AssetReference, Task>? _navigateAsset;
    private bool _disposed;

    internal GameDataTab(LocalizationController localization)
    {
        _localization = localization;
        _layouts = new Thug2LayoutsPane(localization);
        _tabs.Initialize(localization);
        _overview.Initialize(localization);
        _records.Initialize(localization);
        _records.SelectionChanged += OnSelectionChanged;
        _records.LinkInvoked += OnLinkInvoked;
        _layouts.SourceLinkInvoked += OnLinkInvoked;
        _localization.Language.Changed += OnLanguageChanged;
        var recordPage = CreateRecordsPage();
        _tabs.SetTabs(
        [
            new DataTabSpec(DataTabKeys.Overview, DataTabKeys.CaptionKey(DataTabKeys.Overview), () => _overview, ShowOverview),
            new DataTabSpec(DataTabKeys.Records, DataTabKeys.CaptionKey(DataTabKeys.Records), () => recordPage, ShowRecords),
            new DataTabSpec(DataTabKeys.Layouts, DataTabKeys.CaptionKey(DataTabKeys.Layouts), () => _layouts, ShowLayoutsAsync)
        ]);
        Content = _tabs;
    }

    private Grid CreateRecordsPage()
    {
        _recordGameTitle.Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"];
        _recordGameTitle.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(_recordGameTitle, AutomationHeadingLevel.Level2);
        AutomationProperties.SetAutomationId(_recordGameTitle, "Records.GameTitle");
        AutomationProperties.SetAutomationId(_recordPlatform, "Records.Platform");
        var badge = new Border
        {
            Style = (Style)Application.Current.Resources["MultitoolCardBorderStyle"],
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _recordPlatform
        };
        _recordHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 440 });
        _recordHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(badge, 1);
        _recordHeader.Children.Add(_recordGameTitle);
        _recordHeader.Children.Add(badge);

        var page = new Grid { RowSpacing = 8 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_records, 1);
        page.Children.Add(_recordHeader);
        page.Children.Add(_records);
        return page;
    }

    internal void BindSource(BrowserSnapshot? source, bool archive) => _source = source;

    internal void ConfigureAssetNavigation(Func<BrowserSnapshot, AssetReference, Task> navigate) => _navigateAsset = navigate;

    /// <summary>Discovers data under the current source lease held by Explore.</summary>
    internal async Task LoadExploreAsync(string path)
    {
        if (_disposed || _source is not { } source)
        {
            return;
        }

        var token = source.CancellationToken;
        var discovered = await Task.Run(async () =>
        {
            var assets = new List<AssetReference>();
            var files = await PsxGameRecordSource.ReadAsync(source.Source, token, assets).ConfigureAwait(false);
            return (Files: files, AssetLinks: new PsxRecordAssetLinks(assets, source.Source.PathComparer));
        }, token);
        if (!_disposed && ReferenceEquals(_source, source) && !token.IsCancellationRequested)
        {
            _files = discovered.Files;
            _assetLinks = discovered.AssetLinks;
            _tabs.MarkSourceReady();
        }
    }

    internal async Task ResetExploreAsync()
    {
        _source = null;
        _files = [];
        _assetLinks = null;
        await _tabs.ResetSourceAsync();
        _layouts.SetCatalog(new Thug2MenuLayoutCatalog([], false));
        if (!_disposed)
        {
            _records.SetRecords([]);
            RefreshRecordHeader();
            _overview.SetFacts([]);
            _overview.SetGroups([]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _localization.Language.Changed -= OnLanguageChanged;
        _records.SelectionChanged -= OnSelectionChanged;
        _records.LinkInvoked -= OnLinkInvoked;
        _layouts.SourceLinkInvoked -= OnLinkInvoked;
        _navigateAsset = null;
        await ResetExploreAsync();
        await _records.DisposeAsync();
    }

    private Task ShowOverview(DataTabFillContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        _overview.SetFacts([new OverviewFact(DocumentText.Resource("GameData.Source"), _source!.Source.DisplayName)]);
        _overview.SetGroups([new OverviewGroup(DocumentText.Resource("GameData.DecodedRecords"),
        [
            Count("Levels", file => file.Levels.Count), Count("Skaters", file => file.Skaters.Count),
            Count("Cheats", file => file.Cheats.Count), Count("Bios", file => file.Bios.Count),
            Count("Tricks", file => file.Tricks.Count), Count("Gaps", file => file.Gaps.Count),
            Count("Movies", file => file.Movies.Count), Count("Text", file => file.GameText.Count),
            Count("Presets", file => file.Premades.Count),
            Count("CreateParts", file => file.CreateParts is { } parts
                ? (long)parts.Heads.Count + parts.UpperBodies.Count + parts.LowerGeometries.Count +
                  parts.LowerBodies.Count + parts.Socks.Count + parts.Shoes.Count
                : 0)
        ])]);
        return Task.CompletedTask;
    }

    private OverviewCount Count(string category, Func<PsxGameRecordSource, long> selector) =>
        new(DocumentText.Resource(PsxGameRecordPresentation.CategoryKey(category)), _files.Sum(selector));

    private Task ShowRecords(DataTabFillContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        if (_files.Count == 0)
        {
            context.MarkEmpty(DocumentText.Resource("GameData.NoRecords"));
        }
        else
        {
            RefreshRecords();
        }
        return Task.CompletedTask;
    }

    private void RefreshRecords()
    {
        RefreshRecordHeader();
        _records.SetRecords(new PsxGameRecordPresentation(_localization.Language.Catalog, _assetLinks).Build(_files));
    }

    private void RefreshRecordHeader()
    {
        var catalog = _localization.Language.Catalog;
        var titleKey = PsxGameRecordSource.SingleGameTitleKey(_files);
        _recordGameTitle.Text = titleKey is null ? string.Empty : catalog.GetString(titleKey);
        _recordPlatform.Text = titleKey is null ? string.Empty : catalog.GetString("GameData.Platform.Psx");
        _recordHeader.Visibility = titleKey is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(_recordGameTitle, titleKey is null ? null : _recordGameTitle.Text);
    }

    private async Task ShowLayoutsAsync(DataTabFillContext context)
    {
        if (_disposed || _source is not { } source)
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.Token, source.CancellationToken);
        var token = cancellation.Token;
        await using var lease = source.AcquireLease();
        var catalog = await Task.Run(() => Thug2MenuLayoutCatalog.ReadAsync(source.Source, token), token);
        token.ThrowIfCancellationRequested();
        if (_disposed || !ReferenceEquals(_source, source))
        {
            return;
        }

        _layouts.SetCatalog(catalog);
        if (catalog.Menus.Count == 0)
        {
            context.MarkEmpty(DocumentText.Resource("GameData.Layouts.Empty"));
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_tabs.IsFilled(DataTabKeys.Records))
        {
            RefreshRecords();
        }
        if (_tabs.IsFilled(DataTabKeys.Layouts))
        {
            _layouts.RefreshLanguage();
        }
    }

    private void OnSelectionChanged(object? sender, RecordSelection? selection)
    {
        if (selection is not null)
        {
            _records.ShowRecord(selection, selection.Record.Data as RecordDocument);
        }
    }

    private async void OnLinkInvoked(object? sender, RecordLinkInvokedEventArgs args)
    {
        if (!_disposed && _source is { } source && args.LinkTarget is AssetReference target && _navigateAsset is { } navigate)
        {
            await navigate(source, target);
        }
    }
}
