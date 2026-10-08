using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Settings;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.WinUI.Controls;

namespace NeversoftMultitool;

/// <summary>Hosts native browsing views under one persistent source and shared Explore shell.</summary>
internal sealed class ExploreWorkspace : IAsyncDisposable
{
    private readonly MainWindow _window;
    private readonly BrowserSession _session = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Dictionary<string, ExploreView> _views;
    private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
    private readonly DisplayLanguage _strings = LiveText.Strings;
    private readonly Grid _assets = new();
    private readonly Dictionary<string, NavigationViewItem> _assetItems = new(StringComparer.Ordinal);
    private string _selectedAsset = "Textures";
    private readonly SourceToolbar _sourceToolbar = new();
    private readonly ThemeLanguageSettings _settings;
    private string? _path;
    private bool _archive;
    private bool _disposed;
    private Task? _disposeTask;

    /// <summary>Reparents native views before the window loads so preview controls retain their lifetime.</summary>
    public ExploreWorkspace(MainWindow window, Grid originalParent, Dictionary<string, ExploreView> views,
        Action showDependencyTools)
    {
        _window = window;
        _views = views;
        Shell = new ExploreShell(_strings) { Margin = new Thickness(12, 8, 12, 8) };
        foreach (var content in views.Values.Select(view => view.Content))
        {
            originalParent.Children.Remove(content);
            if (content.Content is Grid layout)
            {
                layout.Padding = new Thickness(0);
            }
            if (content.FindName("BrowseHeader") is FrameworkElement header)
            {
                header.Visibility = Visibility.Collapsed;
            }
            content.Visibility = Visibility.Visible;
        }

        Shell.DataContent = views["ScriptDecompiler"].Content;
        Shell.MapsContent = views["Levels"].Content;
        var assetNavigation = Shell.NavigationItems.Single(item => (string)item.Tag == "assets");
        assetNavigation.IsExpanded = true;
        foreach (var (tag, key) in new[]
                 {
                     ("Textures", "Explore.Textures"), ("RleBitmaps", "Explore.Bitmaps"),
                     ("MeshConverter", "Explore.Meshes"), ("AudioConverter", "Explore.Audio"),
                     ("VideoConverter", "Explore.Video")
                 })
        {
            var content = views[tag].Content;
            _assets.Children.Add(content);
            content.Visibility = tag == "Textures" ? Visibility.Visible : Visibility.Collapsed;
            var item = new NavigationViewItem { Tag = tag };
            LiveText.Bind(item, ContentControl.ContentProperty, key);
            AutomationProperties.SetAutomationId(item, "Explore.AssetKind." + tag);
            _assetItems.Add(tag, item);
            assetNavigation.MenuItems.Add(item);
        }

        Shell.AssetsContent = _assets;
        Shell.SelectedView = "assets";
        Shell.SelectedViewChanged += OnViewChanged;
        Shell.SourceHeader = BuildSourceHeader(showDependencyTools);
        _settings = new ThemeLanguageSettings(window.Localization, "NeversoftMultitool", (FrameworkElement)window.Content);
        _settings.AdditionalContent = CreateLabel("Settings.ToolsHint");
        PreferencesContent = _settings;
        _strings.Changed += OnLanguageChanged;
    }

    /// <summary>Gets the persistent shared shell hosted by the main window.</summary>
    public ExploreShell Shell { get; }

    /// <summary>Gets visible application-wide theme and language controls.</summary>
    public FrameworkElement PreferencesContent { get; }

    /// <summary>The sidebar item for the selected native view.</summary>
    public NavigationViewItem SelectedNavigationItem => Shell.SelectedView == "assets"
        ? _assetItems[_selectedAsset] : Shell.SelectedNavigationItem;

    /// <summary>Checks whether an item belongs to this workspace without changing selection.</summary>
    /// <param name="item">The host's selected navigation item.</param>
    /// <returns>True for a shared view or a native asset category.</returns>
    public bool IsNavigationItem(object? item) => Shell.NavigationItems.Any(candidate => ReferenceEquals(candidate, item)) ||
        _assetItems.Values.Any(candidate => ReferenceEquals(candidate, item));

    /// <summary>Selects a native asset category or shared view from the host navigation.</summary>
    /// <param name="item">The host's selected navigation item.</param>
    /// <returns>True when the item belongs to this workspace.</returns>
    public bool TrySelectNavigation(object? item)
    {
        if (item is NavigationViewItem { Tag: string tag } navigation &&
            _assetItems.TryGetValue(tag, out var registered) && ReferenceEquals(navigation, registered))
        {
            return Select(tag);
        }
        return Shell.TrySelectView(item);
    }

    /// <summary>Loads portable preferences without changing existing conversion-tool path settings.</summary>
    public Task InitializeAsync() => _settings.InitializeAsync();

    /// <summary>Opens one folder or archive for all browsing views while serializing native scan transitions.</summary>
    public async Task OpenAsync(string path, bool archive)
    {
        await _loadGate.WaitAsync();
        IAssetSource? source = null;
        try
        {
            if (_disposed)
            {
                return;
            }

            SetBusy(true);
            source = archive ? await Task.Run<IAssetSource>(() => new ExploreArchiveSource(path)) : new FolderAssetSource(path);
            if (_disposed)
            {
                return;
            }
            try
            {
                await _session.ReplaceAsync(source);
            }
            catch (Exception exception) when (ReferenceEquals(_session.Current?.Source, source))
            {
                // Publication transfers ownership before retiring the previous source.
                // Keep the new source usable even if an old cancellation callback fails.
                if (!_disposed)
                {
                    _window.SetLocalizedStatus("Status.SourceCleanup", exception.Message);
                }
            }
            source = null;
            if (_disposed)
            {
                return;
            }
            _path = Path.GetFullPath(path);
            _archive = archive;
            _sourceToolbar.SourcePath = _path;
            _loaded.Clear();
            MeshTabScanSession.Instance.Clear();
            foreach (var view in _views.Values)
            {
                await view.ResetAsync();
                if (_disposed)
                {
                    return;
                }
                if (view.Content.FindName("InputPathText") is TextBox input)
                {
                    input.Text = _path;
                }
            }

            await LoadSelectedAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException
                                             or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!_disposed)
            {
                _window.SetLocalizedStatus("Status.SourceOpen", exception.Message);
            }
        }
        finally
        {
            try
            {
                if (source is not null && !ReferenceEquals(_session.Current?.Source, source))
                {
                    await source.DisposeAsync();
                }
            }
            finally
            {
                try
                {
                    if (!_disposed)
                    {
                        SetBusy(false);
                    }
                }
                finally { _loadGate.Release(); }
            }
        }
    }

    /// <summary>Selects the shared view corresponding to an existing cross-tab navigation identifier.</summary>
    public bool Select(string tag)
    {
        if (!_views.ContainsKey(tag))
        {
            return false;
        }

        if (tag == "Levels")
        {
            Shell.SelectedView = "maps";
        }
        else if (tag == "ScriptDecompiler")
        {
            Shell.SelectedView = "data";
        }
        else
        {
            var changed = _selectedAsset != tag;
            _selectedAsset = tag;
            foreach (var (assetTag, view) in _views.Where(pair => pair.Key is not ("Levels" or "ScriptDecompiler")))
            {
                view.Content.Visibility = assetTag == tag ? Visibility.Visible : Visibility.Collapsed;
            }
            if (Shell.SelectedView != "assets")
            {
                Shell.SelectedView = "assets";
            }
            else if (changed)
            {
                _ = LoadSelectedAssetAsync();
            }
        }

        return true;
    }

    /// <summary>Retires the session and drains active scans before the window finishes closing.</summary>
    /// <returns>The retained shutdown task shared by concurrent or reentrant owners.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _disposed = true;
            _ = CompleteDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Completes shutdown after source retirement, scan completion and preference disposal are all attempted.</summary>
    /// <param name="completion">The task source published before cancellation callbacks can reenter shutdown.</param>
    /// <returns>Completion after success or all cleanup failures have been retained.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        var failures = new List<Exception>();
        try
        {
            Shell.SelectedViewChanged -= OnViewChanged;
            _strings.Changed -= OnLanguageChanged;
            await _session.DisposeAsync();
        }
        catch (Exception exception) { failures.Add(exception); }
        try
        {
            await _loadGate.WaitAsync();
            _loadGate.Release();
        }
        catch (Exception exception) { failures.Add(exception); }
        try { await _settings.DisposeAsync(); }
        catch (Exception exception) { failures.Add(exception); }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Explore shutdown failed.", failures));
        }
    }

    /// <summary>Registers existing source operations in the common native command bar.</summary>
    /// <param name="showDependencyTools">The existing contextual dependency settings action.</param>
    /// <returns>The retained common source toolbar.</returns>
    private SourceToolbar BuildSourceHeader(Action showDependencyTools)
    {
        _sourceToolbar.Margin = new Thickness(0, 0, 0, 8);
        _sourceToolbar.SetLocalization(_window.Localization, "Explore.NoSource");
        _sourceToolbar.AddCommand("Explore.OpenFolder", "Explore.OpenFolder", new FontIcon { Glyph = "\uE8B7" }, OnOpenFolder);
        _sourceToolbar.AddCommand("Explore.OpenArchive", "Explore.OpenArchive", new FontIcon { Glyph = "\uE8E5" }, OnOpenArchive);
        _sourceToolbar.AddCommand("Explore.Refresh", "Explore.Refresh", new FontIcon { Glyph = "\uE72C" }, OnRefresh);
        _sourceToolbar.AddCommand("Explore.DependencyTools", "Explore.DependencyTools", new FontIcon { Glyph = "\uE90F" },
            (_, _) => showDependencyTools());
        return _sourceToolbar;
    }

    /// <summary>Builds a wrapped label whose text refreshes without replacing its control.</summary>
    /// <param name="key">The invariant display resource.</param>
    /// <param name="fontSize">The label's font size.</param>
    /// <returns>The persistent text control.</returns>
    private static TextBlock CreateLabel(string key, double fontSize = 14)
    {
        var label = new TextBlock { FontSize = fontSize, TextWrapping = TextWrapping.Wrap };
        LiveText.Bind(label, TextBlock.TextProperty, key);
        return label;
    }

    /// <summary>Updates shared navigation labels while retaining source leases and all native view instances.</summary>
    private void OnLanguageChanged(object? sender, EventArgs args) => Shell.RefreshLocalization(_strings.Catalog);

    /// <summary>Opens a folder using the common source controls.</summary>
    private async void OnOpenFolder(object sender, RoutedEventArgs args)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path is not null)
        {
            await OpenAsync(path, false);
        }
    }

    /// <summary>Opens an archive or ROM without constraining native format detection to one pane's suffix list.</summary>
    private async void OnOpenArchive(object sender, RoutedEventArgs args)
    {
        var path = await FilePickerHelper.PickFileAsync(["*"]);
        if (path is not null)
        {
            await OpenAsync(path, true);
        }
    }

    /// <summary>Refreshes the current source and clears cached per-view discovery.</summary>
    private async void OnRefresh(object sender, RoutedEventArgs args)
    {
        if (_path is not null)
        {
            await OpenAsync(_path, _archive);
        }
    }

    /// <summary>Loads the newly selected top-level view from the already opened source.</summary>
    private async void OnViewChanged(object? sender, string view) => await EnsureSelectedAsync();

    /// <summary>Loads the selected category and reports unexpected failures at the navigation boundary.</summary>
    /// <returns>A task completed after the serialized scan or its failure notification.</returns>
    private async Task LoadSelectedAssetAsync()
    {
        try
        {
            await EnsureSelectedAsync();
        }
        catch (Exception exception)
        {
            if (!_disposed)
            {
                _window.SetLocalizedStatus("Status.ViewLoad", exception.Message);
            }
        }
    }

    /// <summary>Serializes lazy native scans and prevents two panes from publishing competing mesh scans.</summary>
    private async Task EnsureSelectedAsync()
    {
        await _loadGate.WaitAsync();
        try
        {
            if (!_disposed)
            {
                SetBusy(true);
                await LoadSelectedAsync();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or OperationCanceledException
                                             or ArgumentException or UnauthorizedAccessException)
        {
            if (!_disposed)
            {
                _window.SetLocalizedStatus("Status.ViewLoad", exception.Message);
            }
        }
        finally
        {
            try
            {
                if (!_disposed)
                {
                    SetBusy(false);
                }
            }
            finally { _loadGate.Release(); }
        }
    }

    /// <summary>Runs the selected native scan once for the current source and retains its source lease until completion.</summary>
    private async Task LoadSelectedAsync()
    {
        if (_path is null)
        {
            return;
        }

        var tag = Shell.SelectedView switch
        {
            "data" => "ScriptDecompiler",
            "maps" => "Levels",
            _ => _selectedAsset
        };
        // Models and Levels share a catalog, but each preview still needs this exact source generation.
        foreach (var pane in _views.Values)
        {
            pane.BindSource?.Invoke(_session.Current, _archive);
        }
        var group = tag is "Levels" or "MeshConverter" ? "meshes" : tag;
        if (_loaded.Contains(group))
        {
            return;
        }

        await using var lease = _session.AcquireCurrent();
        if (lease is null)
        {
            return;
        }

        var view = _views[tag];
        if (_archive)
        {
            await (view.LoadArchiveWithSnapshot is { } loadArchive
                ? loadArchive(_path, lease.Snapshot)
                : view.LoadArchive(_path));
        }
        else
        {
            await (view.LoadFolderWithSnapshot is { } loadFolder
                ? loadFolder(_path, lease.Snapshot)
                : view.LoadFolder(_path));
        }
        if (!_disposed)
        {
            _loaded.Add(group);
        }
    }

    /// <summary>Disables source and category changes during native scans while keeping native cancel controls active.</summary>
    private void SetBusy(bool busy)
    {
        foreach (var button in _sourceToolbar.PrimaryCommands.OfType<AppBarButton>())
        {
            button.IsEnabled = !busy;
        }
        foreach (var item in _assetItems.Values)
        {
            item.IsEnabled = !busy;
        }
    }
}
