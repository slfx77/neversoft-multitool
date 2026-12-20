// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Settings;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.GameData;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Settings;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Controls;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Workspaces;

namespace NeversoftMultitool;

/// <summary>Hosts native browsing views under one persistent source and shared Explore shell.</summary>
internal sealed class ExploreWorkspace : IAsyncDisposable, IExploreSourceActions
{
    private readonly MainWindow _window;
    private readonly BrowserSession _session = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly ExclusiveWorkflowOperation _sourceActions;
    private readonly Dictionary<string, ExploreView> _views;
    private readonly NavigationViewItem _assetNavigation;
    private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
    private readonly DisplayLanguage _strings;
    private readonly Grid _workspace = new();
    private readonly SourceBar _sourceBar;
    private readonly List<Button> _sourceCommands = [];
    private readonly SettingsView _settings;
    private (string Game, string? Platform)? _sourceIdentity;
    private string? _path;
    private bool _archive;
    private bool _disposed;
    private Task? _disposeTask;
    private Task _routeLoad = Task.CompletedTask;

    /// <summary>Reparents native views before the window loads so preview controls retain their lifetime.</summary>
    /// <param name="window">The owner of the localization and native window services.</param>
    /// <param name="originalParent">The original parent of the retained native views.</param>
    /// <param name="thumbnailCache">The existing window-owned cache shared by every thumbnail producer.</param>
    /// <param name="views">The supported browsing views and their source operations.</param>
    public ExploreWorkspace(MainWindow window, Grid originalParent, ApplicationThumbnailCache thumbnailCache,
        Dictionary<string, ExploreView> views)
    {
        _window = window;
        _strings = window.DisplayLanguage;
        _views = views;
        _sourceActions = new ExclusiveWorkflowOperation(
            () => SetBusy(true), () => SetBusy(false), ReportSourceFailure);
        Shell = new ExploreShell(_strings);
        Shell.SetHostActive(false);
        foreach (var (tag, view) in views)
        {
            view.BindSourceActions?.Invoke(this);
            view.BindNavigation?.Invoke(NavigateSource);
            var content = view.Content;
            originalParent.Children.Remove(content);
            if (content.Content is Grid layout)
            {
                layout.Padding = new Thickness(0);
            }
            if (content.FindName("BrowseHeader") is FrameworkElement header)
            {
                header.Visibility = Visibility.Collapsed;
            }
            if (view.Host is not null)
            {
                // The hosting pane shows it as one of its tabs; the window's markup starts every page folded away.
                content.Visibility = Visibility.Visible;
                continue;
            }
            content.Visibility = Visibility.Collapsed;
            _workspace.Children.Add(content);
            Shell.RegisterPane(new ExplorePaneRegistration(tag, () => content,
                SelectVariant: content is FilesTab files ? files.SelectVariant : null));
        }

        Shell.WorkspaceContent = _workspace;
        Shell.RegisterRoute(new ExploreRouteRegistration("GameData", "data", new("GameData"), IsDefault: true));
        Shell.RegisterRoute(new ExploreRouteRegistration("Levels", "maps", new("Levels"), IsDefault: true));
        // Files and Models share the same tree, previews, selection and extraction session.
        // The converter still owns the animation bank, skeleton and batch conversion workflows.
        Shell.RegisterRoute(new ExploreRouteRegistration("Files", "assets", new("Files"), "Explore.Assets.Files",
            "Explore.AssetKind.Files", true) { InView = true }, window.Localization);
        _assetNavigation = Shell.NavigationItems.Single(item => (string)item.Tag == "assets");
        _assetNavigation.IsExpanded = true;
        Shell.RegisterRoute(new ExploreRouteRegistration("Models", "assets", new("Files", "Models"),
            "Explore.Assets.Models", "Explore.AssetKind.Models") { InView = true }, window.Localization);
        Shell.RegisterRoute(new ExploreRouteRegistration("MeshConverter", "assets", new("MeshConverter"),
            "Explore.Assets.ModelConverter", "Explore.AssetKind.MeshConverter") { InView = true }, window.Localization);

        Shell.SelectRoute("Files");
        Shell.NavigationSelectionChanged += OnNavigationChanged;
        _sourceBar = CreateSourceBar();
        Shell.SourceHeader = _sourceBar;
        _settings = new SettingsView(window.Localization, "NeversoftMultitool", (FrameworkElement)window.Content)
            .UseExploreLayout().AddRestoreDefaults().AddAppearance().AddLanguage().AddThumbnailCache(thumbnailCache);
        PreferencesContent = _settings;
        _strings.Changed += OnLanguageChanged;
    }

    /// <summary>Gets the persistent shared shell hosted by the main window.</summary>
    public ExploreShell Shell { get; }

    /// <summary>Gets the retained application-wide appearance, language and thumbnail storage controls.</summary>
    public FrameworkElement PreferencesContent { get; }

    /// <summary>The sidebar item for the selected native view.</summary>
    public NavigationViewItem SelectedNavigationItem => Shell.SelectedRouteNavigationItem;

    /// <summary>Checks whether an item belongs to this workspace without changing selection.</summary>
    /// <param name="item">The host's selected navigation item.</param>
    /// <returns>True for a shared view or a native asset category.</returns>
    public bool IsNavigationItem(object? item) => Shell.NavigationItems.Any(candidate => ReferenceEquals(candidate, item) ||
        candidate.MenuItems.Any(child => ReferenceEquals(child, item)));

    /// <summary>Selects an asset category or shared view from the host navigation; Assets always opens Files.</summary>
    /// <param name="item">The host's selected navigation item.</param>
    /// <returns>True when the item belongs to this workspace.</returns>
    public bool TrySelectNavigation(object? item)
    {
        if (_disposed || _sourceActions.IsBusy)
        {
            return false;
        }
        if (ReferenceEquals(item, _assetNavigation))
        {
            Shell.SelectRoute("Files");
            return true;
        }
        return Shell.TrySelectNavigationItem(item);
    }

    /// <summary>Loads portable preferences without changing existing conversion-tool path settings.</summary>
    /// <returns>The settings owner's initialization task, or a completed task after retirement begins.</returns>
    public Task InitializeAsync() => _disposed ? Task.CompletedTask : _settings.InitializeAsync();

    /// <summary>Refreshes thumbnail storage status when the host shows the retained settings view.</summary>
    /// <returns>Completion of the settings refresh, or immediate completion after retirement begins.</returns>
    public Task RefreshSettingsAsync() => _disposed ? Task.CompletedTask : _settings.RefreshAsync();

    /// <summary>Admits one complete source-open action, including startup callers, while the workspace remains live.</summary>
    /// <param name="path">The captured folder or archive path.</param>
    /// <param name="archive">Whether the existing archive factory should open the path.</param>
    /// <returns>Completion after adoption, scanning and reporting; competing or retired actions are rejected.</returns>
    public Task OpenAsync(string path, bool archive) =>
        RunAsync(() => Task.FromResult<ExploreSourceRequest?>(new ExploreSourceRequest(path, archive)));

    /// <summary>Runs a borrowed tab source command inside the workspace's existing admission and shutdown drain.</summary>
    /// <param name="choose">The original native picker and application source classification.</param>
    /// <param name="afterOpen">Optional selected-file continuation using the newly adopted, leased snapshot.</param>
    /// <param name="reportFailure">The originating workflow's error callback, or null for source-toolbar reporting.</param>
    /// <returns>Completion after picker, adoption, continuation and reporting, or immediately when unavailable.</returns>
    /// <exception cref="ArgumentNullException">The chooser is null.</exception>
    /// <exception cref="InvalidOperationException">The caller is outside the owning window thread.</exception>
    public Task RunAsync(Func<Task<ExploreSourceRequest?>> choose,
        Func<BrowserSnapshot, Task>? afterOpen = null, Action<Exception>? reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(choose);
        if (!_window.DispatcherQueue.HasThreadAccess)
        {
            throw new InvalidOperationException("Explore source commands require their owning window thread.");
        }
        if (_disposed || _window.IsWindowClosing)
        {
            return Task.CompletedTask;
        }
        return _sourceActions.RunAsync(async () =>
        {
            try
            {
                if (_disposed || _window.IsWindowClosing)
                {
                    return;
                }
                var request = await choose();
                if (_disposed || _window.IsWindowClosing || request is not { } selected)
                {
                    return;
                }
                var snapshot = await OpenCoreAsync(selected.Path, selected.Archive);
                if (_disposed || _window.IsWindowClosing || snapshot is null
                    || !ReferenceEquals(_session.Current, snapshot) || snapshot.CancellationToken.IsCancellationRequested)
                {
                    return;
                }
                if (afterOpen is not null)
                {
                    await using var lease = _session.AcquireCurrent();
                    if (lease is null || !ReferenceEquals(lease.Snapshot, snapshot)
                        || snapshot.CancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                    await afterOpen(snapshot);
                }
            }
            catch (Exception error) when (!_disposed && !_window.IsWindowClosing && reportFailure is not null)
            {
                try { reportFailure(error); }
                catch (Exception reportingError) { throw new AggregateException(error, reportingError); }
            }
        });
    }

    /// <summary>Runs an already admitted source action without nesting admission inside its picker.</summary>
    /// <param name="path">The path captured by the caller or accepted picker.</param>
    /// <param name="archive">Whether to use the existing archive source factory.</param>
    /// <returns>The exact newly adopted snapshot after successful scanning, or null after retirement or a caught failure.</returns>
    private async Task<BrowserSnapshot?> OpenCoreAsync(string path, bool archive)
    {
        if (_disposed || _window.IsWindowClosing)
        {
            return null;
        }
        _window.ClearWindowStatus();
        await _loadGate.WaitAsync();
        IAssetSource? source = null;
        try
        {
            if (_disposed || _window.IsWindowClosing)
            {
                return null;
            }

            SetBusy(true);
            source = archive ? await Task.Run<IAssetSource>(() => new ExploreArchiveSource(path)) : new FolderAssetSource(path);
            if (_disposed || _window.IsWindowClosing)
            {
                return null;
            }
            var openedSource = source;
            try
            {
                await _session.ReplaceAsync(openedSource);
            }
            catch (Exception exception) when (ReferenceEquals(_session.Current?.Source, openedSource))
            {
                // Publication transfers ownership before retiring the previous source.
                // Keep the new source usable even if an old cancellation callback fails.
                if (!_disposed && !_window.IsWindowClosing)
                {
                    _window.SetLocalizedStatus("Status.SourceCleanup", Core.Browse.ExploreSourceFailure.Reason(exception));
                }
            }
            source = null;
            var adoptedSnapshot = _session.Current;
            if (adoptedSnapshot is null || !ReferenceEquals(adoptedSnapshot.Source, openedSource))
            {
                return null;
            }
            _window.RefreshWorkflowStatus();
            if (_disposed || _window.IsWindowClosing)
            {
                return null;
            }
            _path = Path.GetFullPath(path);
            _archive = archive;
            _sourceBar.SourcePath = _path;
            _sourceIdentity = null;
            RefreshSourceIdentity();
            _loaded.Clear();
            foreach (var view in _views.Values)
            {
                await view.ResetAsync();
                if (_disposed || _window.IsWindowClosing)
                {
                    return null;
                }
                if (view.Content.FindName("InputPathText") is TextBox input)
                {
                    input.Text = _path;
                }
            }

            await LoadSelectedAsync();
            if (!IsCurrentSource(adoptedSnapshot))
            {
                return null;
            }
            _ = DetectSourceIdentityAsync(adoptedSnapshot);
            return adoptedSnapshot;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException
                                             or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!_disposed && !_window.IsWindowClosing)
            {
                Core.Browse.ExploreSourceFailure.Report(_window.SetLocalizedStatus, exception, path);
            }
            return null;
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
                    if (!_disposed && !_window.IsWindowClosing)
                    {
                        SetBusy(false);
                    }
                }
                finally { _loadGate.Release(); }
            }
        }
    }

    /// <summary>Preserves the owning window's route projection for a still-current source without reopening it.</summary>
    /// <param name="tag">The existing registered Explore destination.</param>
    /// <param name="snapshot">The originating pane's exact source generation.</param>
    private void NavigateSource(string tag, BrowserSnapshot snapshot)
    {
        if (!_window.DispatcherQueue.HasThreadAccess || _disposed || _window.IsWindowClosing || _sourceActions.IsBusy
            || !_views.ContainsKey(tag) || !ReferenceEquals(_session.Current, snapshot)
            || snapshot.CancellationToken.IsCancellationRequested)
        {
            return;
        }
        _window.SelectTab(tag);
    }

    /// <summary>Opens a concrete resource in its original Assets listing.</summary>
    internal async Task OpenAssetAsync(BrowserSnapshot snapshot, AssetReference target)
    {
        if (_disposed || _window.IsWindowClosing || _sourceActions.IsBusy || !ReferenceEquals(_session.Current, snapshot))
        {
            return;
        }

        try
        {
            _window.SelectTab("Files");
            await _routeLoad;
            if (!_disposed && ReferenceEquals(_session.Current, snapshot) && Shell.SelectedPresentation?.PaneId == "Files" &&
                _views["Files"].Content is FilesTab files && !await files.ShowAssetAsync(snapshot, target))
            {
                _window.SetLocalizedStatus("GameData.ResourceUnavailable", target.Path);
            }
        }
        catch (OperationCanceledException) when (snapshot.CancellationToken.IsCancellationRequested)
        {
            // The link belonged to the source that just closed.
        }
        catch (Exception error)
        {
            ReportSourceFailure(error);
        }
    }

    internal async Task OpenLevelAssetAsync(BrowserSnapshot snapshot, AssetReference target)
    {
        if (_disposed || _window.IsWindowClosing || _sourceActions.IsBusy || !ReferenceEquals(_session.Current, snapshot))
        {
            return;
        }

        try
        {
            _window.SelectTab("Levels");
            await _routeLoad;
            if (!_disposed && ReferenceEquals(_session.Current, snapshot) && Shell.SelectedPresentation?.PaneId == "Levels" &&
                _views["Levels"].Content is LevelsTab levels && !levels.ShowLevelAsset(snapshot, target))
            {
                _window.SetLocalizedStatus("Levels.AssetUnavailable", target.Path);
            }
        }
        catch (OperationCanceledException) when (snapshot.CancellationToken.IsCancellationRequested)
        {
            // The link belonged to the source that just closed.
        }
        catch (Exception error)
        {
            ReportSourceFailure(error);
        }
    }

    /// <summary>Selects the shared view corresponding to an existing cross-tab navigation identifier.</summary>
    public bool Select(string tag)
    {
        if (_disposed || _sourceActions.IsBusy || !_views.TryGetValue(tag == "Models" ? "Files" : tag, out var view))
        {
            return false;
        }

        if (view.Host is { } host)
        {
            Shell.SelectRoute(host.Route);
            return host.Select();
        }
        Shell.SelectRoute(tag);
        return true;
    }

    /// <summary>Closes source and navigation admission, then drains complete actions and scans before retiring settings.</summary>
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

    /// <summary>Starts source cancellation and waits for admitted picker, open and navigation actions before settings retire.</summary>
    /// <param name="completion">The task source published before cancellation callbacks can reenter shutdown.</param>
    /// <returns>Completion after success or all cleanup failures have been retained.</returns>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        var failures = new List<Exception>();
        var actions = _sourceActions.DisposeAsync();
        try
        {
            Shell.NavigationSelectionChanged -= OnNavigationChanged;
            Shell.SetHostActive(false);
            _strings.Changed -= OnLanguageChanged;
            SetBusy(true);
        }
        catch (Exception exception) { failures.Add(exception); }
        try
        {
            await _session.DisposeAsync();
        }
        catch (Exception exception) { failures.Add(exception); }
        try { await actions; }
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

    /// <summary>Creates the shared source line with the existing source operations as its commands.</summary>
    /// <returns>The source bar shown above every Explore view.</returns>
    private SourceBar CreateSourceBar()
    {
        var bar = new SourceBar(_window.Localization, "Explore.NoSource");
        _sourceCommands.Add(bar.AddCommand("Source.OpenFile", "Explore.OpenArchive", OnOpenArchive));
        _sourceCommands.Add(bar.AddCommand("Source.OpenFolder", "Explore.OpenFolder", OnOpenFolder));
        _sourceCommands.Add(bar.AddCommand("Explore.Refresh", "Explore.Refresh", OnRefresh, "\uE72C"));
        return bar;
    }

    private bool IsCurrentSource(BrowserSnapshot snapshot) => !_disposed && !_window.IsWindowClosing &&
        ReferenceEquals(_session.Current, snapshot) && !snapshot.CancellationToken.IsCancellationRequested;

    /// <summary>Shows a recognized game from the existing format readers after the initial view is usable.</summary>
    private async Task DetectSourceIdentityAsync(BrowserSnapshot snapshot)
    {
        try
        {
            await using var lease = snapshot.AcquireLease();
            var token = snapshot.CancellationToken;
            var identity = await Task.Run<(string Game, string? Platform)?>(async () =>
            {
                var records = await PsxGameRecordSource.ReadAsync(snapshot.Source, token);
                var layouts = await Thug2MenuLayoutCatalog.ReadAsync(snapshot.Source, token);
                if (layouts.Menus.Count != 0)
                {
                    return records.Any(static record => record.GameTitleKey is not null) ? null
                        : ("GameData.Layouts.Thug2", layouts.IsPc ? "GameData.Layouts.Pc" : null);
                }

                if (PsxGameRecordSource.SingleGameTitleKey(records) is { } title)
                {
                    return (title, "GameData.Platform.Psx");
                }

                if (records.Any(static record => record.GameTitleKey is not null))
                {
                    return null;
                }

                if (await ReadLoosePlayStationGameTitleAsync(snapshot.Source, token) is { } looseTitle)
                {
                    return (looseTitle, "GameData.Platform.Psx");
                }

                return await NgageLevelCatalog.MatchesRetailSourceAsync(snapshot, token)
                    ? ("GameData.Title.Thps1", "GameData.Platform.Ngage") : null;
            }, token);
            if (IsCurrentSource(snapshot))
            {
                _sourceIdentity = identity;
                RefreshSourceIdentity();
            }
        }
        catch (OperationCanceledException) when (snapshot.CancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Explore source identification failed: {0}", error);
        }
    }

    private static Task<string?> ReadLoosePlayStationGameTitleAsync(IAssetSource source, CancellationToken token)
    {
        if (source is not ExploreArchiveSource file ||
            !file.DisplayName.EndsWith(".psx", StringComparison.OrdinalIgnoreCase) || file.BorrowFileSystem() is not null)
        {
            return Task.FromResult<string?>(null);
        }

        var path = new Uri(file.Id).LocalPath;
        return MeshConverterTabFileScanner.ScanFile(new FileSystemAssetSource(path), token) is
            { IsPsx: true, IsLevelContent: true }
            ? PsxGameRecordSource.TryReadGameTitleForLooseLevelAsync(path, token)
            : Task.FromResult<string?>(null);
    }

    private void RefreshSourceIdentity()
    {
        var catalog = _strings.Catalog;
        _sourceBar.SetDetection(_sourceIdentity is { } identity ? catalog.GetString(identity.Game) : null,
            _sourceIdentity?.Platform is { } platform ? catalog.GetString(platform) : null);
    }

    /// <summary>Updates shared navigation labels while retaining source leases and all native view instances.</summary>
    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        if (!_disposed)
        {
            Shell.RefreshLocalization(_strings.Catalog);
            RefreshSourceIdentity();
        }
    }

    /// <summary>Owns the complete folder-picker continuation through source adoption or cancellation.</summary>
    private void OnOpenFolder(object sender, RoutedEventArgs args) =>
        _ = RunAsync(() => PickSourceAsync(archive: false));

    /// <summary>Opens an archive or ROM without constraining native format detection to one pane's suffix list.</summary>
    private void OnOpenArchive(object sender, RoutedEventArgs args) =>
        _ = RunAsync(() => PickSourceAsync(archive: true));

    /// <summary>Chooses the toolbar source inside complete source admission without replacing it on dismissal.</summary>
    /// <param name="archive">Whether to show the original wildcard archive picker instead of the folder picker.</param>
    /// <returns>The captured application source request, or null on dismissal or window retirement.</returns>
    private async Task<ExploreSourceRequest?> PickSourceAsync(bool archive)
    {
        if (_disposed || _window.IsWindowClosing)
        {
            return null;
        }
        var path = archive
            ? await _window.WindowServices.PickFileAsync(["*"])
            : await _window.WindowServices.PickFolderAsync();
        return !_disposed && !_window.IsWindowClosing && path is not null
            ? new ExploreSourceRequest(path, archive) : null;
    }

    /// <summary>Refreshes the current source and clears cached per-view discovery.</summary>
    private void OnRefresh(object sender, RoutedEventArgs args)
    {
        if (!_disposed && _path is not null)
        {
            _ = OpenAsync(_path, _archive);
        }
    }

    /// <summary>Loads the selected registered route while retaining all pane instances and source ownership.</summary>
    /// <param name="sender">The existing shared navigation owner.</param>
    /// <param name="args">The route-selection notification, independent of global host activation.</param>
    private void OnNavigationChanged(object? sender, EventArgs args) => _routeLoad = LoadSelectedAssetAsync();

    /// <summary>Owns navigation's complete scan and scoped failure callback alongside source actions.</summary>
    /// <returns>A task completed after the admitted scan and reporting, or immediately when busy or retiring.</returns>
    private Task LoadSelectedAssetAsync() => _sourceActions.RunAsync(EnsureSelectedAsync);

    /// <summary>Serializes lazy native scans and reports failures only to the admitted pane and source.</summary>
    private async Task EnsureSelectedAsync()
    {
        if (_disposed)
        {
            return;
        }
        await _loadGate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }
            SetBusy(true);
            // Capture after admission and busy notifications. The loader reads the same
            // selection and acquires its source lease before its first asynchronous wait.
            var selected = Shell.SelectedPresentation;
            var snapshot = _session.Current;
            var status = selected is null ? null : _window.CreateWorkflowServices(selected.PaneId,
                () => !_disposed && !_window.IsWindowClosing && snapshot is not null &&
                      ReferenceEquals(_session.Current, snapshot) && !snapshot.CancellationToken.IsCancellationRequested);
            try
            {
                await LoadSelectedAsync();
            }
            catch (Exception exception)
            {
                // Diagnostics remain observable even after this route or source retires.
                System.Diagnostics.Trace.TraceError("Explore.{0}: {1}", selected?.PaneId, exception);
                status?.SetStatusResource("Status.ViewLoad", Core.Browse.ExploreSourceFailure.Reason(exception));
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
        if (Shell.SelectedPresentation is { } selected)
        {
            await LoadViewAsync(selected.PaneId);
        }
    }

    /// <summary>Loads a view shown as a tab of another pane, such as the Script Decompiler in Data, once per source.</summary>
    /// <param name="tag">The view's identifier.</param>
    /// <returns>Completion after the view's scan for the current source.</returns>
    internal async Task LoadHostedViewAsync(string tag)
    {
        if (_disposed)
        {
            return;
        }
        await _loadGate.WaitAsync();
        try
        {
            await LoadViewAsync(tag);
        }
        finally { _loadGate.Release(); }
    }

    /// <summary>Runs one view's native scan once for the current source and retains its source lease until completion.</summary>
    /// <param name="tag">The view's identifier.</param>
    private async Task LoadViewAsync(string tag)
    {
        if (_disposed || _path is null)
        {
            return;
        }

        var group = tag is "Levels" or "MeshConverter" ? "meshes" : tag;
        await using var lease = _session.AcquireCurrent();
        if (lease is null)
        {
            return;
        }

        // The shared catalog has two presenters; bind each to the same exact leased source.
        var snapshot = lease.Snapshot;
        foreach (var (paneId, pane) in _views)
        {
            if (_disposed) { return; }
            pane.BindStatus?.Invoke(_window.CreateWorkflowServices(paneId,
                () => !_disposed && ReferenceEquals(_session.Current, snapshot)));
            pane.BindSource?.Invoke(snapshot, _archive);
        }
        if (_disposed || _loaded.Contains(group)) { return; }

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

    /// <summary>Disables source and Explore navigation during complete actions or retirement, retaining native cancel controls.</summary>
    /// <param name="busy">Whether a gate-owned scan is still active.</param>
    private void SetBusy(bool busy)
    {
        busy |= _disposed || _sourceActions.IsBusy;
        foreach (var button in _sourceCommands)
        {
            button.IsEnabled = !busy;
        }
        foreach (var item in Shell.NavigationItems)
        {
            item.IsEnabled = !busy;
            foreach (var child in item.MenuItems.OfType<NavigationViewItem>())
            {
                child.IsEnabled = !busy;
            }
        }
    }

    /// <summary>Reports unexpected source-action failures while their window presentation remains live.</summary>
    /// <param name="exception">The original picker, source-open or presentation failure.</param>
    private void ReportSourceFailure(Exception exception)
    {
        if (!_disposed && !_window.IsWindowClosing) { Core.Browse.ExploreSourceFailure.Report(_window.SetLocalizedStatus, exception, null); }
    }
}
