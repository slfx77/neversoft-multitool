using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.WinUI.Layout;
using Slfx77.Multitool.WinUI.Images;
using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

/// <summary>
///     World-scale content — level geometry, object banks and worldzones — split
///     out of Meshes &amp; Characters.
/// </summary>
/// <remarks>
///     Levels want a different tool than characters do: a first-person camera, the
///     level's own display layers, and an export that reproduces a view rather than
///     a turntable. They shared a tab with an Animations pane and a skeleton picker
///     that never applied to them.
///     <para>
///         Scanning is shared through <see cref="MeshTabScanSession" /> — the tabs
///         render complementary slices of one scan, so a level can never appear in
///         both lists bound to the same mutable row.
///     </para>
/// </remarks>
public sealed partial class LevelsTab : UserControl, IDisposable, IAsyncDisposable
{
    private const MeshScanSlice Slice = MeshScanSlice.Levels;

    private readonly MeshConverterTabBatchRunner _batchRunner;
    private readonly ObservableCollection<MeshFileEntry> _items = [];
    private readonly MeshConverterTabOperationCoordinator _operationCoordinator;
    private readonly MeshExportWorkflow _exportWorkflow;
    private readonly List<Exception> _nonRetryableDisposalFailures = [];
    private MeshTabScanSession? _scan;

    private readonly Dictionary<string, bool> _visibilityOverrides = new(StringComparer.Ordinal);

    /// <summary>Set while the code is driving the pickers, so their handlers stand down.</summary>
    private bool _applyingViewMode;

    private DebouncedAction? _filesFilterDebounce;
    private string _filesFilterText = "";

    /// <summary>The 2D source for the selected level, or null when it has no picture.</summary>
    private ILevel2DSource? _level2D;

    private Level2DLayer _level2DLayer = Level2DLayer.Art;
    private bool _disposed;
    private Task? _disposeTask;
    private Exception? _scanDisposalFailure;
    private Exception? _previewDisposalFailure;
    private MeshConverterTabPreview? _preview;

    /// <summary>Set while the projection change is refilling the direction picker.</summary>
    private bool _refillingDirections;


    /// <summary>The user's explicit choice, once made; null means "use the level's default".</summary>
    private bool? _userChoseTwoDimensional;

    private MeshFileEntry? _visibilityEntry;

    public LevelsTab()
    {
        InitializeComponent();
        _preview = new MeshConverterTabPreview(ModelViewer);
        FilesListView.ItemsSource = _items;

        _filesFilterDebounce = new DebouncedAction(
            DispatcherQueue, TimeSpan.FromMilliseconds(400), ApplyFilesFilter);

        _operationCoordinator = new MeshConverterTabOperationCoordinator(
            ConversionProgress, ConvertButton, CancelButton);
        _exportWorkflow = new MeshExportWorkflow(
            () => _scan?.AcquireSourceLease() ?? throw new InvalidOperationException("No mesh scan is available for export."),
            UpdateUiState, error => MainWindow.Instance?.SetStatus($"Export failed: {error.Message}"),
            _operationCoordinator.Dispose);
        _batchRunner = new MeshConverterTabBatchRunner(_operationCoordinator, DispatcherQueue);


        // Selected here rather than in XAML so SelectionChanged can't fire
        // mid-InitializeComponent against not-yet-created elements.
        PanelSelector.SelectedItem = ExportPanelItem;
        _applyingViewMode = true;
        ViewModeSelector.SelectedItem = View3DItem;
        _applyingViewMode = false;
        InitialiseProjectionPickers();

        // Kept alive by their Click subscriptions on the panel buttons.
        _ = new PanelCollapseController(
            FileListColumn, LeftSplitter, LeftPanelContent, LeftCollapsedStrip,
            CollapseLeftPanelButton, ExpandLeftPanelButton);
        _ = new PanelCollapseController(
            SidePanelColumn, RightSplitter, RightPanelContent, RightCollapsedStrip,
            CollapseRightPanelButton, ExpandRightPanelButton);

        // Kept alive by its SizeChanged/width-callback subscriptions.
        _ = new PanelWidthClamp(
            ContentColumnsGrid, FileListColumn, ViewerColumn, SidePanelColumn);

    }

    private MeshConverterTabPreview Preview => _preview!;

    private bool ShowingTwoDimensional =>
        ReferenceEquals(ViewModeSelector.SelectedItem, View2DItem);

    private LevelExportProjection SelectedProjection =>
        (ProjectionCombo.SelectedItem as ComboBoxItem)?.Tag is LevelExportProjection p
            ? p
            : LevelExportProjection.Isometric;

    private LevelExportView SelectedDirection =>
        (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag is LevelExportView v
            ? v
            : LevelExportProjections.Directions(SelectedProjection)[0];

    /// <summary>Binds the catalog owned by this window before either pane loads a source.</summary>
    /// <param name="scan">The same scan owner supplied to Models and Levels.</param>
    internal void BindScanSession(MeshTabScanSession scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (_scan is not null)
        {
            _scan.Changed -= OnScanSessionChanged;
        }
        _scan = scan;
        _scan.Changed += OnScanSessionChanged;
        OnScanSessionChanged();
    }

    /// <summary>Clears stale browsing previews when the window publishes another source.</summary>
    internal async Task ResetExploreAsync()
    {
        try
        {
            if (_scan is not null)
            {
                await _scan.CancelAndDrainAsync();
            }
        }
        finally
        {
            if (_preview is not null)
            {
                await _preview.ClearAsync();
            }
        }
    }

    /// <summary>Starts observed asynchronous shutdown for legacy synchronous callers.</summary>
    public void Dispose() => _ = ObserveDisposalAsync();

    /// <summary>Reports asynchronous cleanup failures without blocking the UI context.</summary>
    private async Task ObserveDisposalAsync()
    {
        try { await DisposeAsync(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError("Mesh pane retirement failed: {0}", error); }
    }

    /// <summary>Closes preview admission before awaiting conversions and releasing the renderer.</summary>
    public ValueTask DisposeAsync()
    {
        if (_disposeTask is null)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _disposed = true;
            _ = CompleteDisposalAsync(completion);
        }
        else if (_disposeTask.IsFaulted)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _disposeTask = completion.Task;
            _ = RetrySourceDisposalAsync(completion);
        }
        return new ValueTask(_disposeTask);
    }

    /// <summary>Retries failed input owners without repeating successful control teardown or hiding other failures.</summary>
    /// <param name="completion">The published retry marker, visible before cleanup callbacks can reenter.</param>
    private async Task RetrySourceDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [.. _nonRetryableDisposalFailures];
        if (_scanDisposalFailure is not null)
        {
            try
            {
                await _scan!.CancelAndDrainAsync();
                _scanDisposalFailure = null;
            }
            catch (Exception error) { _scanDisposalFailure = error; failures.Add(error); }
        }
        try { await _exportWorkflow.DisposeAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (_previewDisposalFailure is not null)
        {
            try
            {
                await _preview!.DisposeAsync();
                _previewDisposalFailure = null;
            }
            catch (Exception error) { _previewDisposalFailure = error; failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            completion.TrySetException(new AggregateException("Mesh pane retirement failed.", failures));
        }
        else
        {
            completion.TrySetResult();
        }
    }

    /// <summary>Visits each preview owner even when cancellation or renderer cleanup fails.</summary>
    /// <param name="completion">The published pane shutdown marker.</param>
    private async Task CompleteDisposalAsync(TaskCompletionSource completion)
    {
        List<Exception> failures = [];
        var exportDrain = _exportWorkflow.DisposeAsync();
        Exception? exportFailure = null;
        if (_scan is not null)
        {
            _scan.Changed -= OnScanSessionChanged;
        }
        try
        {
            if (_scan is not null)
            {
                await _scan.CancelAndDrainAsync();
            }
        }
        catch (Exception error) { _scanDisposalFailure = error; }
        try { await exportDrain; }
        catch (Exception error) { exportFailure = error; }
        try
        {
            if (_preview is not null)
            {
                await _preview.DisposeAsync();
            }
        }
        catch (Exception error) { _previewDisposalFailure = error; }
        try { ModelViewer.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        _filesFilterDebounce = null;
        _nonRetryableDisposalFailures.AddRange(failures);
        if (_scanDisposalFailure is not null)
        {
            failures.Add(_scanDisposalFailure);
        }
        if (_previewDisposalFailure is not null)
        {
            failures.Add(_previewDisposalFailure);
        }
        if (exportFailure is not null)
        {
            failures.Add(exportFailure);
        }
        if (failures.Count == 0)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(new AggregateException("Mesh pane retirement failed.", failures));
        }
    }

    // ---- Scanning ----

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void InputBrowse_Click(object sender, RoutedEventArgs e)
    {
        var path = await FolderPickerHelper.PickFolderAsync();
        if (path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, false);
        }
    }

    /// <summary>Requires the exact Explore generation rather than reopening a path-only source.</summary>
    internal Task LoadExploreFolderAsync(string path) => LoadExploreFolderAsync(path, null);

    /// <summary>Loads the shared window catalog from its retained folder generation.</summary>
    internal Task LoadExploreFolderAsync(string path, BrowserSnapshot? snapshot) => LoadScanAsync(path, false, snapshot);

    /// <summary>Opens a source through the window's shared Explore session.</summary>
    private async void SelectArchive_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickerHelper.PickFileAsync(
        [
            ".ps2", ".psp", ".pak", ".wad", ".pre", ".prx", ".pkr", ".z64", ".gba", ".gbc", ".nds", ".gob", ".dz",
            ".jar"
        ]);
        if (path is not null && MainWindow.Instance is { } window)
        {
            await window.OpenExploreSourceAsync(path, true);
        }
    }

    /// <summary>Requires the exact Explore generation rather than reopening a path-only source.</summary>
    internal Task LoadExploreArchiveAsync(string path) => LoadExploreArchiveAsync(path, null);

    /// <summary>Loads the shared window catalog from its retained archive generation.</summary>
    internal Task LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadScanAsync(path, true, snapshot);

    /// <summary>Delegates discovery and cancellation to the single window-owned scan coordinator.</summary>
    /// <param name="path">The original folder or archive path.</param>
    /// <param name="archive">Whether the source is an archive.</param>
    /// <param name="snapshot">The exact source retained through scanning.</param>
    private async Task LoadScanAsync(string path, bool archive, BrowserSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_disposed)
        {
            return;
        }
        var scan = _scan ?? throw new InvalidOperationException("The mesh scan session is not bound.");
        InputPathText.Text = path;
        await scan.LoadAsync(path, archive, snapshot, () => DescribeScanResult(archive ? Path.GetFileName(path) : null));
        if (!_disposed && !snapshot.CancellationToken.IsCancellationRequested)
        {
            UpdateUiState();
        }
    }

    /// <summary>
    ///     A scan finding only characters is a normal outcome here, not a failure —
    ///     say where they went rather than reporting nothing found.
    /// </summary>
    private string DescribeScanResult(string? archiveName)
    {
        var levels = (_scan?.CountIn(MeshScanSlice.Levels) ?? 0);
        var models = (_scan?.CountIn(MeshScanSlice.Models) ?? 0);
        var where = archiveName == null ? "" : $" in {archiveName}";

        return levels switch
        {
            0 when models == 0 => $"No supported mesh entries found{where}.",
            0 => $"No levels{where} — {models:N0} model(s) are in Meshes & Characters.",
            _ when models == 0 => $"Found {levels:N0} level(s){where}.",
            _ => $"Found {levels:N0} level(s){where}; {models:N0} model(s) are in Meshes & Characters."
        };
    }


    private void OnScanSessionChanged()
    {
        if (_disposed)
        {
            return;
        }
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(OnScanSessionChanged);
            return;
        }

        if (_scan is null)
        {
            return;
        }
        _scan.FillSlice(Slice, _items);
        if (InputPathText != null && _scan.SourcePath.Length > 0)
        {
            InputPathText.Text = _scan.SourcePath;
        }

        UpdateUiState();
    }

    private void GoToModels_Click(object sender, RoutedEventArgs e)
    {
        var models = (_scan?.CountIn(MeshScanSlice.Models) ?? 0);
        MainWindow.Instance?.SelectTab("MeshConverter");
        // After the jump: NavView_SelectionChanged clears the status bar.
        MainWindow.Instance?.SetStatus($"{models:N0} model(s) from the last scan.");
    }

    // ---- List state ----

    private void UpdateUiState()
    {
        var hasFiles = _items.Count > 0;

        FileListCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        EmptyStatePanel.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;

        var models = (_scan?.CountIn(MeshScanSlice.Models) ?? 0);
        if (!hasFiles && models > 0)
        {
            EmptyStateTitle.Text = "No levels in this scan";
            EmptyStateDetail.Text =
                $"The last scan found {models:N0} model(s) but no world-scale content. "
                + "Characters, props and collision meshes open in Meshes & Characters.";
            GoToModelsButton.Visibility = Visibility.Visible;
        }
        else if (!hasFiles)
        {
            EmptyStateTitle.Text = "No levels loaded";
            EmptyStateDetail.Text =
                "Select a folder (scanned recursively) or a game archive. Level geometry, "
                + "object banks and their companions are resolved automatically; characters "
                + "and props open in Meshes & Characters.";
            GoToModelsButton.Visibility = Visibility.Collapsed;
        }

        ConvertButton.IsEnabled = !_disposed && _exportWorkflow?.IsBusy != true
                                  && _items.Any(i => i is { IsChecked: true, IsGbcLevel: false })
                                  && SelectedOutputFormat() != null;
        ExportGlbCheckbox.IsEnabled = _items.Any(i => !i.IsGbcLevel);
        ExportBlendCheckbox.IsEnabled = ExportGlbCheckbox.IsEnabled;
        UpdateWorldzoneExportSettingsVisibility();
        UpdateLevelObjectExportSettingsVisibility();
        UpdateCollisionOverlayExportSettingsVisibility();
        UpdateOutputSizeText();
        UpdateRenderButtons();
    }

    /// <summary>The chosen output format, or null when neither box is ticked.</summary>
    private MeshOutputFormat? SelectedOutputFormat()
    {
        var glb = ExportGlbCheckbox.IsChecked == true;
        var blend = ExportBlendCheckbox.IsChecked == true;
        return (glb, blend) switch
        {
            (true, true) => MeshOutputFormat.Both,
            (true, false) => MeshOutputFormat.Glb,
            (false, true) => MeshOutputFormat.Blend,
            _ => null
        };
    }

    private void UpdateRenderButtons()
    {
        var available = !_disposed && _exportWorkflow?.IsBusy != true;
        if (ShowingTwoDimensional)
        {
            RenderPngButton.IsEnabled = available && _level2D != null;
            RenderPngButton.Content = "Export image as PNG...";
            RenderSettingsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var hasGlb = ModelViewer.LastGlbBytes is { Length: > 0 };
        var checkedCount = _items.Count(i => i is { IsChecked: true, IsGbcLevel: false });
        RenderPngButton.IsEnabled = available && (hasGlb || checkedCount > 0);
        RenderPngButton.Content = "Export render as PNG...";
        RenderSettingsPanel.Visibility = Visibility.Visible;
        UpdateOutputSizeText();
    }

    /// <summary>
    ///     Export settings apply to checked rows, which need not be the row
    ///     currently selected for preview. Keep the viewport control tied to
    ///     selection, but expose export lighting/scale whenever the operation
    ///     scope contains an actual content-detected worldzone.
    /// </summary>
    private void UpdateWorldzoneExportSettingsVisibility()
    {
        if (WorldzoneExportSettingsSection == null)
        {
            return;
        }

        WorldzoneExportSettingsSection.Visibility = _items.Any(static entry =>
            entry is { IsChecked: true, IsPakWorldzone: true })
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateLevelObjectExportSettingsVisibility()
    {
        if (ExportIncludeLevelObjectsCheckbox == null)
        {
            return;
        }

        ExportIncludeLevelObjectsCheckbox.Visibility = _items.Any(static entry =>
            entry is { IsChecked: true, HasSupportedLevelObjectCompanion: true })
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateCollisionOverlayExportSettingsVisibility()
    {
        if (ExportIncludeCollisionOverlayCheckbox == null)
        {
            return;
        }

        ExportIncludeCollisionOverlayCheckbox.Visibility = _items.Any(static entry =>
            entry is { IsChecked: true, HasSupportedCollisionOverlayCompanion: true })
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateDisplaySettingsVisibility(MeshFileEntry? entry)
    {
        WorldzoneViewportSettingsSection.Visibility = entry?.IsPakWorldzone == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        DisplayIncludeLevelObjectsCheckbox.Visibility =
            entry?.HasSupportedLevelObjectCompanion == true
                ? Visibility.Visible
                : Visibility.Collapsed;
        DisplayIncludeCollisionOverlayCheckbox.Visibility =
            entry?.HasSupportedCollisionOverlayCompanion == true
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private WorldzoneTimeOfDay GetSelectedPreviewWorldzoneTimeOfDay()
    {
        var tag = (WorldzoneTimeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return tag == "night" ? WorldzoneTimeOfDay.Night : WorldzoneTimeOfDay.Day;
    }

    private string GetSelectedPreviewLightingMode() =>
        GetSelectedPreviewWorldzoneTimeOfDay() == WorldzoneTimeOfDay.Night ? "night" : "day";

    private WorldzoneTimeOfDay GetSelectedExportWorldzoneTimeOfDay() =>
        ExportWorldzoneNightToggle.IsOn ? WorldzoneTimeOfDay.Night : WorldzoneTimeOfDay.Day;

    private bool ShouldIncludeLevelObjectsInExport() =>
        ExportIncludeLevelObjectsCheckbox.IsChecked != false;

    private bool ShouldIncludeLevelObjectsInPreview() =>
        DisplayIncludeLevelObjectsCheckbox.IsChecked != false;

    private bool ShouldIncludeCollisionOverlayInExport() =>
        ExportIncludeCollisionOverlayCheckbox.IsChecked == true;

    private bool ShouldIncludeCollisionOverlayInPreview() =>
        DisplayIncludeCollisionOverlayCheckbox.IsChecked == true;

    /// <summary>The preview time of day for one entry: only a worldzone has one.</summary>
    private WorldzoneTimeOfDay PreviewTimeFor(MeshFileEntry entry) =>
        entry.IsPakWorldzone ? GetSelectedPreviewWorldzoneTimeOfDay() : WorldzoneTimeOfDay.All;

    private bool TryGetWorldzoneScale(out float scale)
    {
        var text = WorldzoneScaleText.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            scale = 1f;
            return true;
        }

        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out scale)
               && float.IsFinite(scale)
               && scale > 0f;
    }

    private bool TryGetWorldzoneScale(IEnumerable<MeshFileEntry> entries, out float scale)
    {
        if (!entries.Any(entry => entry.IsPakWorldzone))
        {
            scale = 1f;
            return true;
        }

        return TryGetWorldzoneScale(out scale);
    }

    private async void DisplayIncludeLevelObjectsCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (FilesListView.SelectedItem is not MeshFileEntry
            {
                HasSupportedLevelObjectCompanion: true
            } entry)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: true);
    }

    private async void DisplayIncludeCollisionOverlayCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (FilesListView.SelectedItem is not MeshFileEntry entry ||
            !entry.HasSupportedCollisionOverlayCompanion)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: true);
    }

    private async void WorldzoneTimeCombo_SelectionChanged(
        object sender, SelectionChangedEventArgs e)
    {
        if (WorldzoneTimeCombo == null || ModelViewer == null)
        {
            return;
        }

        var selectedTime = GetSelectedPreviewWorldzoneTimeOfDay();
        if (FilesListView?.SelectedItem is not MeshFileEntry { IsPakWorldzone: true } entry)
        {
            await ModelViewer.SetLightingModeAsync("day");
            return;
        }

        await ModelViewer.SetLightingModeAsync(
            selectedTime == WorldzoneTimeOfDay.Night ? "night" : "day");

        await Preview.InitializeAsync();
        // A newer selection or another lighting change may have landed while the
        // viewer round-tripped; that request owns the preview, not this one.
        if (!ReferenceEquals(FilesListView.SelectedItem, entry) ||
            GetSelectedPreviewWorldzoneTimeOfDay() != selectedTime)
        {
            return;
        }

        await ReloadPreviewAsync(entry, preserveCamera: false);
    }

    private void ViewModeSelector_SelectionChanged(
        SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_applyingViewMode || ImageViewer == null || ModelViewer == null)
        {
            return;
        }

        _userChoseTwoDimensional = ShowingTwoDimensional;
        ApplyViewMode();
    }

    /// <summary>
    ///     Show the surface the current mode selects and hide the other.
    /// </summary>
    /// <remarks>
    ///     Focus moves with the surface: the 3D viewer owns WASD, F and P, and
    ///     leaving focus on a hidden WebView sends those keys nowhere the user can see.
    /// </remarks>
    private void ApplyViewMode()
    {
        var twoD = ShowingTwoDimensional;
        LayerCombo.Visibility = twoD ? Visibility.Visible : Visibility.Collapsed;
        ImageViewer.Visibility = twoD ? Visibility.Visible : Visibility.Collapsed;
        ModelViewer.Visibility = twoD ? Visibility.Collapsed : Visibility.Visible;

        if (twoD)
        {
            RenderTwoDimensional();
            ImageViewer.Focus(FocusState.Programmatic);
        }
        else
        {
            ModelViewer.Focus(FocusState.Programmatic);
        }

        UpdateRenderButtons();
    }

    /// <summary>
    ///     Point the 2D surface at one level, and choose the opening mode.
    /// </summary>
    /// <remarks>
    ///     The default is per format — a GBA level opens on the picture it was
    ///     authored as — but the user's explicit choice wins for the rest of the
    ///     session. It is deliberately NOT persisted: it is a way of looking at one
    ///     level, not a preference about the app.
    /// </remarks>
    private void BindTwoDimensionalSource(MeshFileEntry? entry)
    {
        _level2D = TryCreateLevel2DSource(entry);

        _applyingViewMode = true;
        LayerCombo.Items.Clear();
        if (_level2D != null)
        {
            foreach (var layer in _level2D.Layers)
            {
                LayerCombo.Items.Add(new ComboBoxItem
                {
                    Content = Level2DViewPolicy.LayerLabel(layer),
                    Tag = layer
                });
            }

            var index = _level2D.Layers.ToList().IndexOf(_level2DLayer);
            LayerCombo.SelectedIndex = index >= 0 ? index : 0;
            _level2DLayer = SelectedLayer();
        }

        var imageOnly = entry?.IsGbcLevel == true;
        var wantTwoD = _level2D != null
                       && (imageOnly || (_userChoseTwoDimensional
                                         ?? (entry != null &&
                                             Level2DViewPolicy.DefaultsToTwoDimensional(entry.FileName))));
        ViewModeSelector.SelectedItem = wantTwoD ? View2DItem : View3DItem;
        View2DItem.IsEnabled = _level2D != null;
        View3DItem.IsEnabled = !imageOnly;
        _applyingViewMode = false;

        ApplyViewMode();
    }

    private static ILevel2DSource? TryCreateLevel2DSource(MeshFileEntry? entry)
    {
        if (entry?.GbcLevelSource is { } gbc)
        {
            return gbc;
        }

        if (entry == null || !Level2DViewPolicy.Supports(entry.FileName))
        {
            return null;
        }

        try
        {
            var rom = entry.Source.TryReadCompanion(GbaLevelCarver.RomEntryName);
            return rom == null
                ? null
                : GbaLevel2DSource.TryCreate(entry.Source.ReadBytes(), rom, entry.FileName);
        }
        catch (Exception)
        {
            // A picture is an extra, never a reason to fail opening the level.
            return null;
        }
    }

    private Level2DLayer SelectedLayer() =>
        (LayerCombo.SelectedItem as ComboBoxItem)?.Tag is Level2DLayer layer ? layer : Level2DLayer.Art;

    private void LayerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingViewMode || _level2D == null)
        {
            return;
        }

        _level2DLayer = SelectedLayer();
        RenderTwoDimensional();
        UpdateRenderButtons();
    }

    private void RenderTwoDimensional()
    {
        if (_level2D == null)
        {
            ImageViewer.Clear();
            return;
        }

        var render = _level2D.Render(_level2DLayer);
        if (render == null)
        {
            ImageViewer.Clear();
            MainWindow.Instance?.SetStatus(
                $"{_level2D.DisplayName}: no {Level2DViewPolicy.LayerLabel(_level2DLayer)} to show.");
            return;
        }

        ImageViewer.SetSource(
            BitmapHelper.CreateFromRgba(render.Value.Width, render.Value.Height, render.Value.Rgba));
        MainWindow.Instance?.SetStatus(
            $"{_level2D.DisplayName} - {Level2DViewPolicy.LayerLabel(_level2DLayer)} "
            + $"{render.Value.Width} x {render.Value.Height} px");
    }

    /// <summary>
    ///     Fill the projection picker and select isometric — a straight-down view
    ///     flattens every wall to nothing, which makes one building look like the next.
    /// </summary>
    private void InitialiseProjectionPickers()
    {
        _refillingDirections = true;
        foreach (var projection in Enum.GetValues<LevelExportProjection>())
        {
            ProjectionCombo.Items.Add(new ComboBoxItem
            {
                Content = LevelExportProjections.Label(projection),
                Tag = projection
            });
        }

        ProjectionCombo.SelectedIndex = (int)LevelExportProjection.Isometric;
        _refillingDirections = false;
        RefillDirections();
    }

    /// <summary>
    ///     The direction names change with the projection ("North at top" only means
    ///     something looking straight down), so the picker is rebuilt per projection.
    /// </summary>
    private void RefillDirections()
    {
        _refillingDirections = true;
        DirectionCombo.Items.Clear();
        foreach (var view in LevelExportProjections.Directions(SelectedProjection))
        {
            DirectionCombo.Items.Add(new ComboBoxItem { Content = view.Label, Tag = view });
        }

        DirectionCombo.SelectedIndex = 0;
        _refillingDirections = false;
        UpdateOutputSizeText();
    }

    private void ProjectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refillingDirections || DirectionCombo == null)
        {
            return;
        }

        RefillDirections();
    }

    private void DirectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refillingDirections)
        {
            return;
        }

        UpdateOutputSizeText();
    }

    private void RenderSizeBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (OutputSizeText == null)
        {
            return;
        }

        UpdateOutputSizeText();
    }

    /// <summary>
    ///     Say what the render will actually be, recomputed on every change, so the
    ///     settings are not a guess. Degrades to a sentence rather than blanking.
    /// </summary>
    private void UpdateOutputSizeText()
    {
        if (OutputSizeText == null)
        {
            return;
        }

        if (FilesListView?.SelectedItem is not MeshFileEntry)
        {
            OutputSizeText.Text = "Select a level to render.";
            return;
        }

        var view = SelectedDirection;
        var edge = (int)Math.Clamp(RenderSizeBox.Value, 64, LevelExportProjections.MaxLongEdge);
        OutputSizeText.Text =
            $"Output: {edge} px on the long edge, framed to the whole level "
            + $"(azimuth {view.Azimuth:0.#}, elevation {view.Elevation:0.##}).";
    }

    private void ExportFormatCheckbox_Changed(object sender, RoutedEventArgs e)
    {
        if (ConvertButton == null)
        {
            return;
        }

        UpdateUiState();
    }

    private void FileCheckbox_Click(object sender, RoutedEventArgs e) => UpdateUiState();

    private void FilesSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items.Where(MatchesCurrentFilter))
        {
            item.IsChecked = true;
        }

        UpdateUiState();
    }

    private void FilesSelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items.Where(MatchesCurrentFilter))
        {
            item.IsChecked = false;
        }

        UpdateUiState();
    }

    private void FilesFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (FilesFilterBox == null)
        {
            return;
        }

        _filesFilterDebounce?.Invoke();
    }

    private bool MatchesCurrentFilter(MeshFileEntry entry) =>
        MeshGuiFileFilterPolicy.Matches(entry.RelativePath, entry.FileName, _filesFilterText);

    private void ApplyFilesFilter()
    {
        _filesFilterText = FilesFilterBox.Text?.Trim() ?? "";
        FileTableBehavior.SetRowFilter(
            FilesTableHost,
            _filesFilterText.Length == 0
                ? null
                : item => item is MeshFileEntry entry && MatchesCurrentFilter(entry));
        UpdateUiState();
    }

    private void PanelSelector_SelectionChanged(
        SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (DisplayPane == null || ExportPane == null)
        {
            return;
        }

        var display = ReferenceEquals(PanelSelector.SelectedItem, DisplayPanelItem);
        DisplayPane.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        ExportPane.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Preview ----

    private async void FilesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        var entry = FilesListView.SelectedItem as MeshFileEntry;
        if (!ReferenceEquals(entry, _visibilityEntry))
        {
            _visibilityEntry = entry;
            _visibilityOverrides.Clear();
        }

        if (entry == null)
        {
            UpdateDisplaySettingsVisibility(null);
            BindTwoDimensionalSource(null);
            await ModelViewer.SetLightingModeAsync("day");
            await Preview.ClearAsync();
            UpdateRenderButtons();
            return;
        }

        UpdateDisplaySettingsVisibility(entry);
        BindTwoDimensionalSource(entry);
        if (entry.IsGbcLevel)
        {
            PopulateVisibilityGroups(null);
            if (_preview != null)
            {
                await _preview.ClearAsync();
            }

            UpdateUiState();
            return;
        }

        await ModelViewer.SetLightingModeAsync(
            entry.IsPakWorldzone ? GetSelectedPreviewLightingMode() : "day");
        if (_disposed || !ReferenceEquals(FilesListView.SelectedItem, entry))
        {
            return;
        }
        await Preview.InitializeAsync();
        await ReloadPreviewAsync(entry, preserveCamera: false);
    }

    /// <summary>
    ///     Rebuild the preview for one entry with the current worldzone lighting
    ///     and level-object settings, then refresh the visibility list from it.
    /// </summary>
    private async Task ReloadPreviewAsync(MeshFileEntry entry, bool preserveCamera)
    {
        if (_disposed || entry.IsGbcLevel || !ReferenceEquals(FilesListView.SelectedItem, entry))
        {
            return;
        }

        var groups = await Preview.LoadPreviewAsync(
            entry,
            PreviewTimeFor(entry),
            _visibilityOverrides.Count == 0 ? null : _visibilityOverrides,
            preserveCamera,
            ShouldIncludeLevelObjectsInPreview(),
            includeCollisionOverlay: ShouldIncludeCollisionOverlayInPreview());
        if (!_disposed && groups != null && ReferenceEquals(FilesListView.SelectedItem, entry))
        {
            PopulateVisibilityGroups(groups);
        }

        UpdateRenderButtons();
    }

    private void PopulateVisibilityGroups(IReadOnlyList<ModelVisibilityGroup>? groups)
    {
        VisibilityGroupsList.ItemsSource = null;
        var hasGroups = groups is { Count: > 0 };
        DisplayEmptyText.Visibility = hasGroups ? Visibility.Collapsed : Visibility.Visible;
        if (!hasGroups)
        {
            return;
        }

        var checkboxes = new List<CheckBox>();
        foreach (var group in groups!)
        {
            var box = new CheckBox
            {
                Content = group.Label,
                IsChecked = _visibilityOverrides.TryGetValue(group.Id, out var on)
                    ? on
                    : group.DefaultEnabled,
                Tag = group.Id
            };
            box.Click += VisibilityGroupCheckbox_Click;
            checkboxes.Add(box);
        }

        VisibilityGroupsList.ItemsSource = checkboxes;
    }

    private async void VisibilityGroupCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string key } box || _visibilityEntry == null)
        {
            return;
        }

        _visibilityOverrides[key] = box.IsChecked == true;

        await ReloadPreviewAsync(_visibilityEntry, preserveCamera: true);
    }

    // ---- Export ----

    private async void Convert_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(ExportCheckedLevelsAsync);

    /// <summary>Captures the checked levels and workflow options before choosing the output directory.</summary>
    private async Task ExportCheckedLevelsAsync()
    {
        var entries = _items.Where(i => i is { IsChecked: true, IsGbcLevel: false }).ToList();
        if (entries.Count == 0)
        {
            return;
        }

        var format = SelectedOutputFormat();
        if (format == null)
        {
            return;
        }

        if (!TryGetWorldzoneScale(entries, out var worldzoneScale))
        {
            MainWindow.Instance?.SetStatus("Worldzone scale must be a positive number.");
            return;
        }

        var timeOfDay = GetSelectedExportWorldzoneTimeOfDay();
        var visibilityEntry = _visibilityEntry;
        var overrides = _visibilityOverrides.Count == 0
            ? null : new Dictionary<string, bool>(_visibilityOverrides, StringComparer.Ordinal);
        var includeLevelObjects = ShouldIncludeLevelObjectsInExport();
        var includeCollisionOverlay = ShouldIncludeCollisionOverlayInExport();
        var outputDir = await FolderPickerHelper.PickFolderAsync();
        if (_disposed || outputDir == null)
        {
            return;
        }

        await _batchRunner.ConvertAsync(
            entries, outputDir, timeOfDay, worldzoneScale, format.Value,
            visibilityEntry: visibilityEntry,
            visibilityOverrides: overrides,
            includeLevelObjects: includeLevelObjects,
            includeCollisionOverlay: includeCollisionOverlay);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operationCoordinator.CancelCurrent();
    }

    private async void RenderPng_Click(object sender, RoutedEventArgs e) => await _exportWorkflow.RunAsync(RenderPngAsync);

    /// <summary>Captures the active layer or scene and render settings before destination selection.</summary>
    private async Task RenderPngAsync()
    {
        if (ShowingTwoDimensional)
        {
            await ExportTwoDimensionalAsync();
            return;
        }

        var view = SelectedDirection;
        var size = (int)Math.Clamp(RenderSizeBox.Value, 64, LevelExportProjections.MaxLongEdge);
        var azimuth = view.Azimuth;
        var elevation = view.Elevation;
        var checkedEntries = _items.Where(i => i is { IsChecked: true, IsGbcLevel: false }).ToList();
        var selected = FilesListView.SelectedItem as MeshFileEntry;
        var overrides = !ReferenceEquals(_visibilityEntry, selected) || _visibilityOverrides.Count == 0
            ? null : new Dictionary<string, bool>(_visibilityOverrides, StringComparer.Ordinal);
        var timeOfDay = GetSelectedExportWorldzoneTimeOfDay();
        var includeLevelObjects = ShouldIncludeLevelObjectsInExport();
        var includeCollisionOverlay = ShouldIncludeCollisionOverlayInExport();

        IEnumerable<MeshFileEntry> scope = checkedEntries;
        if (checkedEntries.Count <= 1 && selected != null)
        {
            scope = [selected];
        }

        if (!TryGetWorldzoneScale(scope, out var worldzoneScale))
        {
            MainWindow.Instance?.SetStatus("Worldzone scale must be a positive number.");
            return;
        }

        if (checkedEntries.Count > 1)
        {
            var outputDir = await FolderPickerHelper.PickFolderAsync();
            if (_disposed || outputDir == null)
            {
                return;
            }

            await _batchRunner.RenderPngBatchAsync(
                checkedEntries, outputDir, size, azimuth, elevation, false,
                timeOfDay, worldzoneScale, selected, overrides,
                includeLevelObjects: includeLevelObjects,
                includeCollisionOverlay: includeCollisionOverlay);
            return;
        }

        var entry = selected ?? checkedEntries.FirstOrDefault();
        if (entry == null)
        {
            return;
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName)
                   + view.StemSuffix;
        var previewGlb = ReferenceEquals(entry, selected) ? ModelViewer.LastGlbBytes : null;
        var requiresEntryRebuild = MeshGuiRenderPolicy.RequiresEntryRebuild(
            entry.IsPakWorldzone, entry.HasSupportedLevelObjectCompanion,
            entry.SupportsExplicitXbxSkeleton, entry.HasSupportedCollisionOverlayCompanion);
        var target = await FilePickerHelper.PickSaveFileAsync(stem, ("PNG image", [".png"]));
        if (_disposed || target == null)
        {
            return;
        }

        var dir = Path.GetDirectoryName(target) ?? ".";
        var saveStem = Path.GetFileNameWithoutExtension(target);

        // A worldzone or level-object companion has to be rebuilt with export
        // settings rather than reusing the preview GLB.
        if (requiresEntryRebuild || previewGlb is not { Length: > 0 } glb)
        {
            await _batchRunner.RenderPngEntryAsync(
                entry, dir, saveStem, size, azimuth, elevation, false,
                timeOfDay, worldzoneScale, overrides,
                includeLevelObjects: includeLevelObjects,
                includeCollisionOverlay: includeCollisionOverlay);
            return;
        }

        await _batchRunner.RenderPngSingleAsync(glb, dir, saveStem, size, azimuth, elevation, false);
    }

    /// <summary>
    ///     Write the 2D layer currently on screen, at its native resolution.
    /// </summary>
    /// <remarks>
    ///     No scaling: the art has one true size and upscaling it would invent
    ///     detail the cartridge never had. The checkerboard the preview draws behind
    ///     transparency is a viewing aid and is not baked in.
    /// </remarks>
    private async Task ExportTwoDimensionalAsync()
    {
        if (_level2D == null)
        {
            return;
        }

        if (FilesListView.SelectedItem is MeshFileEntry { GbcLevelSource: { } gbc } gbcEntry)
        {
            var layer = _level2DLayer;
            var gbcStem = gbc.EntryName[..^GbcLevel2DSource.EntrySuffix.Length]
                          + Level2DViewPolicy.LayerStemSuffix(layer);
            var gbcTarget = await FilePickerHelper.PickSaveFileAsync(gbcStem, ("PNG image", [".png"]));
            if (_disposed || gbcTarget == null)
            {
                return;
            }

            var operation = _operationCoordinator.Begin("Exporting PNG", indeterminate: true);
            try
            {
                await Task.Run(() => GbcLevelTabOperations.ExportPng(gbcEntry, layer, gbcTarget), operation.Token);
                operation.TrySetSuccessStatus($"Wrote {gbc.Width} x {gbc.Height} px -> {Path.GetFileName(gbcTarget)}");
            }
            catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
            {
                operation.SetStatus("Export cancelled");
            }
            catch (Exception ex)
            {
                operation.SetStatus($"Export failed: {ex.Message}");
            }
            finally
            {
                operation.Complete();
            }

            return;
        }

        var render = _level2D.Render(_level2DLayer);
        if (render == null)
        {
            MainWindow.Instance?.SetStatus("Nothing to export in this view.");
            return;
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(
                       FilesListView.SelectedItem is MeshFileEntry entry
                           ? entry.FileName
                           : _level2D.DisplayName)
                   + Level2DViewPolicy.LayerStemSuffix(_level2DLayer);

        var target = await FilePickerHelper.PickSaveFileAsync(stem, ("PNG image", [".png"]));
        if (_disposed || target == null)
        {
            return;
        }

        var imageOperation = _operationCoordinator.Begin("Exporting PNG", indeterminate: true);
        try
        {
            var image = render.Value;
            await Task.Run(() => ImageWriter.WritePng(target, image.Width, image.Height, image.Rgba), imageOperation.Token);
            imageOperation.TrySetSuccessStatus(
                $"Wrote {image.Width} x {image.Height} px -> {Path.GetFileName(target)}");
        }
        catch (OperationCanceledException) when (imageOperation.Token.IsCancellationRequested)
        {
            imageOperation.SetStatus("Export cancelled");
        }
        catch (Exception ex)
        {
            imageOperation.SetStatus($"Export failed: {ex.Message}");
        }
        finally
        {
            imageOperation.Complete();
        }
    }
}
