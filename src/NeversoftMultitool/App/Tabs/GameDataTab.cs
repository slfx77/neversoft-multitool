// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.Core.Localization;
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
using Slfx77.Multitool.WinUI.Workspaces;
using WinRT;

namespace NeversoftMultitool;

/// <summary>Hosts source-scoped records and layouts in Explore's Data destination.</summary>
[GeneratedWinRTExposedType]
internal sealed partial class GameDataTab : UserControl, IAsyncDisposable
{
    private readonly LocalizationController _localization;
    private readonly DataTabHost _tabs = new();
    private readonly OverviewView _overview = new();
    private readonly Border _records = new();
    private RecordsPage? _recordsPage;
    // The type an Overview count asked for, opened once the Records page is built.
    private string? _wantedType;
    private readonly Thug2LayoutsPane _layouts;
    private DataTabSpec? _scripts;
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
        _overview.CountInvoked += OnCountInvoked;
        _layouts.SourceLinkInvoked += OnLinkInvoked;
        _localization.Language.Changed += OnLanguageChanged;
        _tabs.SetTabs(Tabs());
        Content = _tabs;
    }

    /// <summary>Adds the Script Decompiler as the last tab; it loads once per source when first shown.</summary>
    /// <param name="scripts">The retained Script Decompiler page.</param>
    /// <param name="load">Loads the page for the current source.</param>
    internal void HostScriptDecompiler(UserControl scripts, Func<Task> load)
    {
        _scripts = new DataTabSpec("Scripts", "UI.ScriptDecompiler", () => scripts, _ => load());
        _tabs.SetTabs(Tabs());
    }

    /// <summary>Shows the Script Decompiler tab.</summary>
    /// <returns>True when the tab is present.</returns>
    internal bool SelectScripts() => _tabs.TrySelect("Scripts");

    /// <summary>Shows a tab by its key.</summary>
    /// <param name="key">The tab's key, such as Records.</param>
    /// <returns>True when the tab is present.</returns>
    internal bool SelectTab(string key) => _tabs.TrySelect(key);

    private IEnumerable<DataTabSpec> Tabs()
    {
        yield return new DataTabSpec(DataTabKeys.Overview, DataTabKeys.CaptionKey(DataTabKeys.Overview), () => _overview, ShowOverview);
        yield return new DataTabSpec(DataTabKeys.Records, DataTabKeys.CaptionKey(DataTabKeys.Records), () => _records, ShowRecordsAsync);
        yield return new DataTabSpec(DataTabKeys.Layouts, DataTabKeys.CaptionKey(DataTabKeys.Layouts), () => _layouts, ShowLayoutsAsync);
        if (_scripts is { } scripts)
        {
            yield return scripts;
        }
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
        await RetireRecordsAsync();
        if (!_disposed)
        {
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
        _layouts.SourceLinkInvoked -= OnLinkInvoked;
        _navigateAsset = null;
        await ResetExploreAsync();
        _layouts.Dispose();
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

    // Each count opens its own type on the Records page; the type keys are the category names.
    private OverviewCount Count(string category, Func<PsxGameRecordSource, long> selector) =>
        new(DocumentText.Resource(PsxGameRecordPresentation.CategoryKey(category)), _files.Sum(selector)) { Target = category };

    private async void OnCountInvoked(object? sender, object target)
    {
        if (_disposed || target is not string type)
        {
            return;
        }
        if (_recordsPage is { } page && _tabs.IsFilled(DataTabKeys.Records))
        {
            _tabs.TrySelect(DataTabKeys.Records);
            await page.OpenAsync(type);
            return;
        }
        _wantedType = type;
        _tabs.TrySelect(DataTabKeys.Records);
    }

    private async Task ShowRecordsAsync(DataTabFillContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        if (_files.Count == 0)
        {
            context.MarkEmpty(DocumentText.Resource("GameData.NoRecords"));
        }
        else
        {
            await RefreshRecordsAsync(context.Token);
        }
    }

    // The shared Records page: types under their headings, a table to compare them and the record beside it.
    private async Task RefreshRecordsAsync(CancellationToken token)
    {
        var source = _source;
        var files = _files;
        var catalog = _localization.Language.Catalog;
        // Words stand before Rules, as on every tool's Records page.
        var roots = new PsxGameRecordPresentation(catalog, _assetLinks).Build(files)
            .OrderBy(static root => root.Key switch { "Text" => 4, "Rules" or "Gaps" => 5, "Movies" => 6, _ => 0 }).ToArray();
        var page = await RecordsPage.CreateAsync(new RecordNodeSource(roots, _localization, key => key switch
        {
            "Gaps" => catalog.GetString(PsxGameRecordPresentation.CategoryKey("Rules")),
            "Text" => catalog.GetString(PsxGameRecordPresentation.CategoryKey("Words")),
            _ => null
        }, RecordColumns(catalog), OpenLinkAsync), _localization, _wantedType ?? _recordsPage?.View.SelectedType);
        _wantedType = null;
        if (_disposed || !ReferenceEquals(_source, source) || !ReferenceEquals(_files, files) || token.IsCancellationRequested)
        {
            await page.DisposeAsync();
            return;
        }
        await RetireRecordsAsync();
        _recordsPage = page;
        _records.Child = page.View;
    }

    private ValueTask RetireRecordsAsync()
    {
        var page = _recordsPage;
        _recordsPage = null;
        _records.Child = null;
        return page?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    // The fields each type is compared by when it opens; a type left out starts with its first varying fields.
    private Dictionary<string, string[]> RecordColumns(IStringCatalog catalog)
    {
        var shared = SharedStrings.Create(_localization.Language.Culture, _localization.Language.IsPseudoLocalized);
        string Field(string key) => catalog.GetString("GameData.Field." + key);
        string Column(string key) => shared.GetString("Records.Column." + key);
        return new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Skaters"] = [Field("Style"), Field("Stance"), Field("Air"), Field("HangTime"), Field("Ollie"), Field("Speed"), Field("Spin"),
                Field("Landing"), Field("Switch"), Field("RailBalance"), Field("LipBalance"), Field("Manuals")],
            ["Presets"] = [Field("Hometown"), Field("Age"), Field("WeightPounds"), Field("Style"), Field("Stance")],
            ["CreateParts"] = [Column("Part"), Column("File"), Column("Index"), Field("GeometryGroup")],
            ["Levels"] = [Field("Location"), Field("Competition"), Field("InitiallyLocked"), Field("Goals")],
            ["Tricks"] = [Field("TrickPoints"), Field("AnimationSlots"), Field("Complete")],
            ["Gaps"] = [Field("GapCategory"), Field("GapPoints"), Field("GapId")],
            ["Text"] = [Column("Index")]
        };
    }

    private Task OpenLinkAsync(object target) =>
        !_disposed && _source is { } source && target is AssetReference asset && _navigateAsset is { } navigate
            ? navigate(source, asset)
            : Task.CompletedTask;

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

    private async void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (_tabs.IsFilled(DataTabKeys.Records) && _source is { } source)
        {
            await RefreshRecordsAsync(source.CancellationToken);
        }
        if (_tabs.IsFilled(DataTabKeys.Layouts))
        {
            _layouts.RefreshLanguage();
        }
    }

    private async void OnLinkInvoked(object? sender, RecordLinkInvokedEventArgs args) => await OpenLinkAsync(args.LinkTarget);
}
