using System.Buffers.Binary;
using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Observes the actual ordinary-image expansion methods without replacing their decoder or owner.</summary>
internal sealed partial class VideoBrowserRetirementProbe
{
    private TextureTab? _textureExpansionTab;
    private LocalizationController? _textureExpansionLocalization;
    private TextureExpansionCase? _textureExpansionCase;
    private readonly List<string> _textureExpansionFiles = [];
    private readonly Dictionary<string, string> _textureExpansionFixtureHashes = [];
    private readonly List<string> _textureExpansionDirectories = [];
    private readonly List<Action> _textureExpansionReleases = [];
    private readonly List<Exception> _textureExpansionReleaseFailures = [];
    private readonly Dictionary<string, object> _textureExpansionDetails = [];
    private bool _textureExpansionSettingsRedirected;
    private int _textureExpansionCaseNumber;

    /// <summary>Runs ten named observations; snapshot-cleanup fault injection remains explicitly unimplemented.</summary>
    private async Task CheckTextureSourceExpansionAsync(string input)
    {
        if (!File.Exists(input))
        {
            throw new FileNotFoundException("The common preserved probe input is absent.", input);
        }
        SetAudioSettingsStorage(Path.Combine(_fixtureDirectory, "image-expansion-settings.json"));
        _textureExpansionSettingsRedirected = true;
        _textureExpansionLocalization = new LocalizationController(new DisplayLanguage(ExploreStrings.Create));
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_root, _textureExpansionLocalization);
        _textureExpansionTab = new TextureTab();
        var status = new WorkflowStatusController(["ImageExpansionProbe"], action =>
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                action();
            }
            else if (!DispatcherQueue.TryEnqueue(() => action()))
            {
                throw new InvalidOperationException("The image expansion status dispatcher rejected its callback.");
            }
        }, static _ => { }, () => _closing);
        var services = new WindowWorkflowServices(this, _textureExpansionLocalization,
            static _ => { }, static (_, _) => { }, static (_, _) => { });
        Invoke(_textureExpansionTab, "ConfigureStatus", new ScopedWindowWorkflowServices(services,
            status.CreateReporter("ImageExpansionProbe", () => !_closing), static (_, _) => { },
            static error => WorkflowStatusMessage.Raw(error.Message)));
        _host.Content = _textureExpansionTab;
        await DrainDispatcherAsync();

        await ObserveTextureExpansionAsync("image-01-strict-png-bmp-gif-worker-flatten-check-focus", CheckTextureDecoderPathsAsync);
        await ObserveTextureExpansionAsync("image-02-collapse-before-read-completion-keeps-cached-result-collapsed", CheckTextureCollapseAsync);
        await ObserveTextureExpansionAsync("image-03-expand-collapse-expand-before-and-after-real-cache-assignment", CheckTextureRenewedIntentAsync);
        await ObserveTextureExpansionAsync("image-04-busy-failed-admission-and-secondary-notification-errors", CheckTextureAdmissionAsync);
        await ObserveTextureExpansionAsync("image-05-expand-all-respects-collapse-all-and-individual-collapse", CheckTextureBatchCollapseAsync);
        await ObserveTextureExpansionAsync("image-06-expand-all-rejected-or-reported-failed-admission-does-not-rebuild", CheckTextureBatchAdmissionAsync);
        await ObserveTextureExpansionAsync("image-07-replacement-drains-held-read-and-retains-failed-source-cleanup", CheckTextureReplacementAsync);
        await ObserveTextureExpansionAsync("image-08-marked-read-cursor-cancellation-SUBSET-retries-source-last", CheckTextureMarkedInputsAsync);
        await ObserveTextureExpansionAsync("image-09-malformed-empty-children-retire-without-error-replay", CheckTextureMalformedAsync);
        await ObserveTextureExpansionAsync("image-10-ordinary-pvr-selected-preview-check-focus-and-shutdown", CheckTexturePvrAndShutdownAsync);
    }

    /// <summary>Records a failed observation before propagating the original scenario error.</summary>
    private async Task ObserveTextureExpansionAsync(string name, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception original)
        {
            try { Check(name, false); }
            catch (Exception recorded) { throw new AggregateException(name, original, recorded); }
            throw;
        }
        Check(name, true);
    }

    /// <summary>Reports exact implemented subcoverage independently of measured observation success.</summary>
    private object GetTextureExpansionCoverage() => new
    {
        coverageStatus = "COVERAGE_INCOMPLETE",
        snapshotFailureInjection = "OPEN",
        snapshotCleanupFailureCovered = false,
        fullTenItemAcceptance = false,
        overallAccepted = false,
        commonFixtureBytes = 4,
        decoderFixtures = new[] { "strict CRC-checked indexed PNG 2x1", "indexed BMP 2x2", "static GIF 2x1", "RGB565 rectangular PVRT 2x2" },
        decoderFixtureKinds = 4,
        sourceFixtureFiles = _textureExpansionFiles.Count,
        maximumAuthoredFixtureBytes = 128,
        readGateSeconds = 5,
        details = _textureExpansionDetails,
        limits = "Actual native controls, row/decoder/source operations and bounded probe-owned cursors; no corpus, image-export, snapshot-cleanup fault, WinRT ABI-throw, or full ten-item acceptance claim."
    };

    /// <summary>Decodes all three real standard-image formats and preserves an independently focused checked row.</summary>
    private async Task CheckTextureDecoderPathsAsync()
    {
        foreach (var fixture in new[] { ("indexed.png", TexturePng()), ("indexed.bmp", TextureBmp()), ("static.gif", TextureGif()) })
        {
            var current = await PrepareTextureExpansionCaseAsync();
            var row = AddTextureExpansionRow(current, fixture.Item1, fixture.Item2);
            var focus = AddTextureExpansionRow(current, "focus.pvr", TexturePvr(), "Pvr");
            await PublishTextureExpansionRowsAsync(current);
            await FocusTextureExpansionRowAsync(focus);
            var browser = GetField<object>(_textureExpansionTab!, "_browser");
            Invoke(browser, "CheckVisible");
            var checkedBefore = CaptureTextureChecks();
            row.Control.ForwardOnly = fixture.Item1.EndsWith(".gif", StringComparison.Ordinal);
            RequireTexture(CacheTextureChildren(row.Row) is null, "The ordinary image was decoded before its uncached chevron.");
            ExpandTextureRow(row.Row);
            await TextureExpansionTask();
            var children = CacheTextureChildren(row.Row);
            RequireTexture(children is { Count: 1 } && ReferenceEquals(children[0].Parent, row.Row)
                && children[0].Index == 0 && children[0].Width == 2
                && children[0].Height == (fixture.Item1.EndsWith(".bmp", StringComparison.Ordinal) ? 2 : 1)
                && row.Row.TextureCount == 1 && !row.Row.IsExpanded
                && TextureItems().Count == 2 && row.Control.ExpansionOpens == 1
                && row.Control.WorkerThread != Environment.CurrentManagedThreadId
                && SameTextureReferences(checkedBefore, CaptureTextureChecks())
                && (bool)Invoke(browser, "IsFocused", focus.Row)!, "Strict image decode/flatten/check/focus identity changed.");
        }
        _textureExpansionDetails["strictDecoders"] = "PNG/BMP/static GIF decoded through actual uncached expansion; GIF uses a forward-only original cursor and the real successful snapshot path.";
    }

    /// <summary>Collapses an actual pending read without canceling its shared discovery.</summary>
    private async Task CheckTextureCollapseAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "collapse.png", TexturePng());
        await PublishTextureExpansionRowsAsync(current);
        row.Control.HoldRead = true;
        ExpandTextureRow(row.Row);
        await row.Control.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollapseTextureRow(row.Row);
        row.Control.Release();
        await TextureExpansionTask();
        RequireTexture(!row.Row.IsExpanded && CacheTextureChildren(row.Row) is { Count: 1 }
            && TextureItems().Count == 1 && row.Control.ExpansionOpens == 1, "A late decoder completion reopened the collapsed row.");
        ExpandTextureRow(row.Row);
        RequireTexture(row.Row.TextureCount == 1 && row.Control.ExpansionOpens == 1, "Explicit expansion did not reuse the real completed cache.");
    }

    /// <summary>Holds only the real post-cache continuation so both pending-intent windows are observable.</summary>
    private async Task CheckTextureRenewedIntentAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "renew.png", TexturePng());
        await PublishTextureExpansionRowsAsync(current);
        row.Control.HoldRead = true;
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("The actual native synchronization context is absent.");
        var gate = new TextureCacheContinuationGate(context, () => CacheTextureChildren(row.Row) is not null);
        _textureExpansionReleases.Add(gate.Release);
        try
        {
            SynchronizationContext.SetSynchronizationContext(gate);
            ExpandTextureRow(row.Row);
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        await row.Control.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollapseTextureRow(row.Row);
        ExpandTextureRow(row.Row);
        var before = row.Row.IsExpanded && CacheTextureChildren(row.Row) is null && row.Control.ExpansionOpens == 1;
        row.Control.Release();
        await gate.Held.Task.WaitAsync(TimeSpan.FromSeconds(5));
        CollapseTextureRow(row.Row);
        ExpandTextureRow(row.Row);
        var after = row.Row.IsExpanded && CacheTextureChildren(row.Row) is { Count: 1 }
            && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is { } pending && ReferenceEquals(pending, row.Row)
            && row.Control.ExpansionOpens == 1 && TextureItems().Count == 1;
        gate.Release();
        await TextureExpansionTask();
        RequireTexture(before && after && row.Control.ExpansionOpens == 1 && TextureItems().Count == 1
            && row.Row.TextureCount == 1 && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is null,
            "Renewed intent either duplicated decoding/publication or missed a real cache-assignment window.");
        _textureExpansionDetails["renewedIntentWindows"] = new[] { "before real CachedChildren assignment", "after real CachedChildren assignment, before native continuation" };
    }

    /// <summary>Exercises real busy rejection, disposed-source acquisition failure and ordered managed notification errors.</summary>
    private async Task CheckTextureAdmissionAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "busy.png", TexturePng());
        var other = AddTextureExpansionRow(current, "other.bmp", TextureBmp());
        await PublishTextureExpansionRowsAsync(current);
        var controller = GetField<RetainedWorkflowOperation>(_textureExpansionTab!, "_expandInputs");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _textureExpansionReleases.Add(() => release.TrySetResult());
        var active = controller.RunTrackedAsync(() => (MediaInputLease)Invoke(current.Lifetime, "AcquireLease")!, () => release.Task);
        ExpandTextureRow(row.Row);
        RequireTexture(controller.IsBusy && !row.Row.IsExpanded && !other.Row.IsExpanded
            && row.Control.ExpansionOpens == 0 && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is null,
            "Busy chevron admission changed unrelated intent or started a decoder.");
        release.TrySetResult();
        await active;

        var reentrantRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _textureExpansionReleases.Add(() => reentrantRelease.TrySetResult());
        Task? reentrantActive = null;
        var pendingMarkersObserved = false;
        PropertyChangedEventHandler admitWhileSettingIntent = (_, args) =>
        {
            if (args.PropertyName == nameof(PsxFileEntry.IsExpanded) && row.Row.IsExpanded)
            {
                pendingMarkersObserved = ReferenceEquals(GetNullableField(_textureExpansionTab!, "_expandingImageSource"), current.Lifetime)
                    && ReferenceEquals(GetNullableField(_textureExpansionTab!, "_expandingImageParent"), row.Row);
                reentrantActive = controller.RunTrackedAsync(
                    () => (MediaInputLease)Invoke(current.Lifetime, "AcquireLease")!, () => reentrantRelease.Task);
            }
        };
        row.Row.PropertyChanged += admitWhileSettingIntent;
        try
        {
            ExpandTextureRow(row.Row);
            await TextureExpansionTask();
            RequireTexture(pendingMarkersObserved && reentrantActive is { IsCompleted: false } && controller.IsBusy
                && !row.Row.IsExpanded && !other.Row.IsExpanded && CacheTextureChildren(row.Row) is null
                && row.Control.ExpansionOpens == 0
                && GetNullableField(_textureExpansionTab!, "_expandingImageSource") is null
                && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is null,
                "Operation-level rejection after real pending-marker admission left row intent or borrowed identity behind.");
        }
        finally
        {
            row.Row.PropertyChanged -= admitWhileSettingIntent;
            reentrantRelease.TrySetResult();
            if (reentrantActive is not null) { await reentrantActive; }
        }
        await ((IAsyncDisposable)current.Lifetime).DisposeAsync();
        ExpandTextureRow(row.Row);
        await TextureExpansionTask();
        RequireTexture(!row.Row.IsExpanded && !other.Row.IsExpanded && CacheTextureChildren(row.Row) is null
            && row.Control.ExpansionOpens == 0 && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is null,
            "Failed real source acquisition left a pending image marker.");

        current = await PrepareTextureExpansionCaseAsync();
        row = AddTextureExpansionRow(current, "notification.png", TexturePng());
        other = AddTextureExpansionRow(current, "untouched.bmp", TextureBmp());
        await PublishTextureExpansionRowsAsync(current);
        var primary = new InvalidOperationException("Original image expansion row notification failure.");
        var secondary = new InvalidOperationException("Secondary collapsed-intent notification failure.");
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(PsxFileEntry.IsExpanded))
            {
                throw row.Row.IsExpanded ? primary : secondary;
            }
        };
        row.Row.PropertyChanged += handler;
        try
        {
            ExpandTextureRow(row.Row);
            var task = TextureExpansionTask();
            await ExpectFailureAsync(task, primary);
            RequireTexture(task.Exception is { } failure && ContainsTextureFailure(failure, secondary)
                && !other.Row.IsExpanded && row.Control.ExpansionOpens == 0
                && GetNullableField(_textureExpansionTab!, "_expandingImageParent") is null,
                "Original and secondary production row-notification failures were not retained together.");
        }
        finally { row.Row.PropertyChanged -= handler; }
        // Reset reports the real historical reader fault once before clearing the retained task.
        await ExpectFailureAsync(ResetTextureExpansionAsync(), primary);
        await ResetTextureExpansionAsync();
        _textureExpansionDetails["notificationFaultBoundary"] = "Actual managed IsExpanded notification from the production setter; no exception is thrown across a WinRT property callback ABI.";
    }

    /// <summary>Rejects late expand-all publication after both native collapse commands change actual intent.</summary>
    private async Task CheckTextureBatchCollapseAsync()
    {
        foreach (var individual in new[] { false, true })
        {
            var current = await PrepareTextureExpansionCaseAsync();
            var row = AddTextureExpansionRow(current, "batch.png", TexturePng());
            var empty = AddTextureExpansionRow(current, "empty.png", [0, 1, 2, 3]);
            await PublishTextureExpansionRowsAsync(current);
            // A genuinely decoded empty child list remains expandable under the existing ordinary policy.
            ExpandTextureRow(empty.Row);
            await TextureExpansionTask();
            RequireTexture(empty.Row.IsExpanded && CacheTextureChildren(empty.Row) is { Count: 0 }, "The real malformed-row control was not expanded.");
            row.Control.HoldRead = true;
            Invoke(_textureExpansionTab!, "ExpandAll_Click", _textureExpansionTab, new RoutedEventArgs());
            await row.Control.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (individual) { CollapseTextureRow(empty.Row); }
            else { Invoke(_textureExpansionTab!, "CollapseAll_Click", _textureExpansionTab, new RoutedEventArgs()); }
            var resets = 0;
            NotifyCollectionChangedEventHandler changed = (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset) { resets++; }
            };
            TextureChanges().CollectionChanged += changed;
            try
            {
                row.Control.Release();
                await TextureExpansionTask();
                RequireTexture(resets == 0 && !empty.Row.IsExpanded && !row.Row.IsExpanded
                    && TextureItems().Count == 2 && CacheTextureChildren(row.Row) is { Count: 1 },
                    "A stale expand-all completion rebuilt or reopened a collapsed view.");
            }
            finally { TextureChanges().CollectionChanged -= changed; }
            ExpandTextureRow(row.Row);
            RequireTexture(row.Row.TextureCount == 1 && row.Control.ExpansionOpens == 1, "A later explicit expand was not usable.");
        }
        _textureExpansionDetails["batchCollapseCommands"] = new[] { "Collapse All", "actual CollapseEntry of a real decoded empty row" };
    }

    /// <summary>Observes no visible rebuild when the real operation refuses or reports failed acquisition.</summary>
    private async Task CheckTextureBatchAdmissionAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "admission.png", TexturePng());
        await PublishTextureExpansionRowsAsync(current);
        var before = TextureItems().Cast<object>().ToArray();
        var resets = 0;
        NotifyCollectionChangedEventHandler changed = (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Reset) { resets++; }
        };
        TextureChanges().CollectionChanged += changed;
        try
        {
            var controller = GetField<RetainedWorkflowOperation>(_textureExpansionTab!, "_expandInputs");
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _textureExpansionReleases.Add(() => release.TrySetResult());
            var active = controller.RunTrackedAsync(() => (MediaInputLease)Invoke(current.Lifetime, "AcquireLease")!, () => release.Task);
            // Exercise the async method's own discoveryCompleted fence, beyond the click handler's earlier busy fence.
            await (Task)Invoke(_textureExpansionTab!, "ExpandAllAsync", current.Lifetime, current.Cancellation.Token)!;
            RequireTexture(resets == 0 && SameTextureReferences(before, TextureItems().Cast<object>().ToArray())
                && row.Control.ExpansionOpens == 0, "Rejected expand-all rebuilt the visible list.");
            release.TrySetResult();
            await active;
            await ((IAsyncDisposable)current.Lifetime).DisposeAsync();
            await (Task)Invoke(_textureExpansionTab!, "ExpandAllAsync", current.Lifetime, current.Cancellation.Token)!;
            RequireTexture(resets == 0 && SameTextureReferences(before, TextureItems().Cast<object>().ToArray())
                && row.Control.ExpansionOpens == 0 && CacheTextureChildren(row.Row) is null,
                "Reported failed acquisition ran discovery or rebuilt the visible list.");
        }
        finally { TextureChanges().CollectionChanged -= changed; }
    }

    /// <summary>Replaces a real browser generation during a borrowed read and retries an actual failed source owner.</summary>
    private async Task CheckTextureReplacementAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "replacement.png", TexturePng());
        await PublishTextureExpansionRowsAsync(current);
        var prerequisite = new ProbeOwner(failOnce: true);
        SetField(current.Lifetime, "_inputOwner", new MediaInputOwner(prerequisite,
            GetField<MediaInputOwner>(current.Lifetime, "_inputOwner")));
        row.Control.HoldRead = true;
        ExpandTextureRow(row.Row);
        await row.Control.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var freshDirectory = Path.Combine(_fixtureDirectory, $"image-expansion-{++_textureExpansionCaseNumber:D2}");
        Directory.CreateDirectory(freshDirectory);
        _textureExpansionDirectories.Add(freshDirectory);
        var freshSource = new FolderAssetSource(freshDirectory);
        await current.Browser.ReplaceAsync(freshSource);
        var freshSnapshot = current.Browser.Current
            ?? throw new InvalidOperationException("The replacement image source generation is absent.");
        var fresh = new TextureExpansionCase(freshDirectory, current.Browser, freshSource);
        _textureExpansionCase = fresh;
        var load = LoadTextureExpansionFolderAsync(freshDirectory, freshSnapshot);
        RequireTexture(!load.IsCompleted && ReferenceEquals(freshSnapshot.Source, freshSource)
            && current.Cancellation.IsCancellationRequested && !freshSnapshot.CancellationToken.IsCancellationRequested
            && await CanReadTextureFixtureAsync(current, row), "Real source replacement released an actively borrowed original source.");
        row.Control.Release();
        await ExpectFailureAsync(load, prerequisite.Failure);
        RequireTexture(prerequisite.Attempts == 1 && prerequisite.Successes == 0 && TextureItems().Count == 0
            && GetNullableField(_textureExpansionTab!, "_source") is null
            && CacheTextureChildren(row.Row) is null && await CanReadTextureFixtureAsync(current, row)
            && ReferenceEquals(current.Browser.Current, freshSnapshot),
            "A fresh tab load bypassed failed old retirement, published stale rows, or lost its actual browser generation.");
        await ResetTextureExpansionAsync();
        RequireTexture(prerequisite.Attempts == 2 && prerequisite.Successes == 1
            && !await CanReadTextureFixtureAsync(current, row), "Explicit reset did not release the original source last.");
        await LoadTextureExpansionFolderAsync(freshDirectory, freshSnapshot);
        fresh.Lifetime = GetField<object>(_textureExpansionTab!, "_source");
        fresh.Cancellation = GetField<CancellationTokenSource>(_textureExpansionTab!, "_scanCts");
        RequireTexture(GetNullableField(_textureExpansionTab!, "_sourceReady") is true
            && ReferenceEquals(GetField<BrowserLease>(fresh.Lifetime, "_sourceLease").Snapshot, freshSnapshot)
            && TextureItems().Count == 0, "The explicit retry did not load the real replacement generation.");
        var freshRow = AddTextureExpansionRow(fresh, "fresh.png", TexturePng());
        await PublishTextureExpansionRowsAsync(fresh);
        RequireTexture(await CanReadTextureFixtureAsync(fresh, freshRow), "The replacement generation never owned its original input.");
        await fresh.Browser.DisposeAsync();
        await ResetTextureExpansionAsync();
        RequireTexture(!await CanReadTextureFixtureAsync(fresh, freshRow)
            && !await CanReadTextureFixtureAsync(current, row), "Replacement cleanup left either source generation open.");
        _textureExpansionDetails["sourceReplacement"] = "Actual BrowserSession.ReplaceAsync publishes a fresh generation during the held old read; failed old prerequisite blocks actual tab load, explicit reset retries, then the fresh generation loads and retires.";
    }

    /// <summary>Generates genuine read/cursor/cancellation markers in the production decoder, never synthetic Data entries.</summary>
    private async Task CheckTextureMarkedInputsAsync()
    {
        foreach (var kind in new[] { "read", "cursor", "cancellation" })
        {
            var current = await PrepareTextureExpansionCaseAsync();
            var row = AddTextureExpansionRow(current, kind + ".png", TexturePng());
            await PublishTextureExpansionRowsAsync(current);
            row.Control.DisposeFailures = 2;
            Exception original;
            if (kind == "cursor") { original = row.Control.DisposeFailure; }
            else if (kind == "cancellation")
            {
                original = new OperationCanceledException("Original controlled image read cancellation.", current.Cancellation.Token);
            }
            else { original = new IOException("Original controlled image read failure."); }
            if (kind != "cursor") { row.Control.ReadFailure = original; }
            if (kind == "cancellation") { row.Control.HoldRead = true; }
            ExpandTextureRow(row.Row);
            if (kind == "cancellation")
            {
                await row.Control.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await current.Cancellation.CancelAsync();
                row.Control.Release();
            }
            await TextureExpansionTask();
            var retained = GetField<IList>(GetField<RetainedWorkflowOperation>(_textureExpansionTab!, "_expandInputs"), "_failedInputs");
            RequireTexture(retained.Count == 1 && RetainedTextureFailureContains(retained, original)
                && row.Control.DisposeAttempts == 1 && row.Control.DisposeSuccesses == 0,
                "The original marked input failure was lost before ordinary task/cache normalization.");
            if (original is OperationCanceledException canceled)
            {
                RequireTexture(canceled.CancellationToken == current.Cancellation.Token && CacheTextureChildren(row.Row) is null,
                    "Marked cancellation lost its original token or installed a stale empty cache.");
            }
            else { RequireTexture(CacheTextureChildren(row.Row) is { Count: 0 }, "The existing empty-child error policy changed."); }
            await current.Browser.DisposeAsync();
            await ExpectFailureAsync(ResetTextureExpansionAsync(), row.Control.DisposeFailure);
            RequireTexture(row.Control.DisposeAttempts == 2 && row.Control.DisposeSuccesses == 0
                && await CanReadTextureFixtureAsync(current, row), "First explicit retry prematurely released the source.");
            await ResetTextureExpansionAsync();
            RequireTexture(row.Control.DisposeAttempts == 3 && row.Control.DisposeSuccesses == 1
                && row.Control.SourceReadableBeforeDependencyClose && !await CanReadTextureFixtureAsync(current, row),
                "Cursor retry/source-last ownership or exact successful close count changed.");
        }
        _textureExpansionDetails["markedInputSubcases"] = new[] { "original IOException plus failed original cursor close", "successful decode plus failed original cursor close", "original cancellation/token plus failed original cursor close" };
        _textureExpansionDetails["snapshotCleanupFailureInjection"] = "OPEN: no snapshot cleanup fault is injected; a cursor fault is never represented as snapshot coverage.";
    }

    /// <summary>Keeps an ordinary malformed image empty and makes subsequent retirement succeed without replay.</summary>
    private async Task CheckTextureMalformedAsync()
    {
        foreach (var name in new[] { "malformed.png", "malformed.bmp" })
        {
            var current = await PrepareTextureExpansionCaseAsync();
            var row = AddTextureExpansionRow(current, name, [1, 2, 3, 4]);
            await PublishTextureExpansionRowsAsync(current);
            ExpandTextureRow(row.Row);
            await TextureExpansionTask();
            var retained = GetField<IList>(GetField<RetainedWorkflowOperation>(_textureExpansionTab!, "_expandInputs"), "_failedInputs");
            RequireTexture(CacheTextureChildren(row.Row) is { Count: 0 } && retained.Count == 0
                && row.Control.DisposeAttempts == 1 && row.Control.DisposeSuccesses == 1,
                "Ordinary malformed input retained a false cleanup owner: " + name);
            await current.Browser.DisposeAsync();
            await ResetTextureExpansionAsync();
            await ResetTextureExpansionAsync();
            RequireTexture(!await CanReadTextureFixtureAsync(current, row),
                "Malformed input replayed a historical fault or retained its source: " + name);
        }
        _textureExpansionDetails["malformedInputs"] = new[] { "four-byte malformed PNG", "four-byte malformed BMP" };
    }

    /// <summary>Exercises ordinary PVR bytes, real selected native preview, checks/focus and actual tab shutdown.</summary>
    private async Task CheckTexturePvrAndShutdownAsync()
    {
        var current = await PrepareTextureExpansionCaseAsync();
        var row = AddTextureExpansionRow(current, "ordinary.pvr", TexturePvr(), "Pvr");
        await PublishTextureExpansionRowsAsync(current);
        var browser = GetField<object>(_textureExpansionTab!, "_browser");
        Invoke(browser, "CheckVisible");
        var checkedBefore = CaptureTextureChecks();
        ExpandTextureRow(row.Row);
        RequireTexture(CacheTextureChildren(row.Row) is { Count: 1 } children && children[0].Index == 0
            && children[0].Width == 2 && children[0].Height == 2 && row.Control.LegacyByteReads == 1,
            "Ordinary non-StandardImage PVR expansion did not execute its real byte-reader branch.");
        await FocusTextureExpansionRowAsync(row);
        var images = GetField<IReadOnlyList<DecodedImage>>(_textureExpansionTab!, "_previewImages");
        RequireTexture(images.Count == 1 && images[0].Width == 2 && images[0].Height == 2
            && images[0].Pixels.Span.SequenceEqual(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255 })
            && ReferenceEquals(GetNullableField(_textureExpansionTab!, "_previewImagesSource"), current.Lifetime)
            && (bool)Invoke(browser, "IsFocused", row.Row)! && SameTextureReferences(checkedBefore, CaptureTextureChecks()),
            "Selected PVR native preview changed literal pixels, checked membership or exact focus.");
        await current.Browser.DisposeAsync();
        await _textureExpansionTab!.DisposeAsync();
        RequireTexture(!await CanReadTextureFixtureAsync(current, row)
            && !GetField<RetainedWorkflowOperation>(_textureExpansionTab, "_expandInputs").IsBusy
            && GetNullableField(_textureExpansionTab, "_source") is null, "Actual TextureTab shutdown left readers or source ownership active.");
        foreach (var fixture in _textureExpansionFixtureHashes)
        {
            RequireTexture(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(fixture.Key, CancellationToken.None))) == fixture.Value,
                "An original authored image fixture changed before cleanup: " + Path.GetFileName(fixture.Key));
        }
        _textureExpansionDetails["unchangedFixtureHashesAfterTabDisposal"] = _textureExpansionFixtureHashes.Count;
        _textureExpansionDetails["pvrCompatibility"] = "Real rectangular RGB565 ordinary decode and selected preview; literal four-color RGBA comparison, exact checked containers/focus, real tab disposal.";
    }

    /// <summary>Starts from a real empty folder scan before attaching controlled original row cursors.</summary>
    private async Task<TextureExpansionCase> PrepareTextureExpansionCaseAsync()
    {
        await ResetTextureExpansionAsync();
        if (_textureExpansionCase is { } previous) { await previous.Browser.DisposeAsync(); }
        var directory = Path.Combine(_fixtureDirectory, $"image-expansion-{++_textureExpansionCaseNumber:D2}");
        Directory.CreateDirectory(directory);
        _textureExpansionDirectories.Add(directory);
        var browser = new BrowserSession();
        var source = new FolderAssetSource(directory);
        await browser.ReplaceAsync(source);
        var snapshot = browser.Current ?? throw new InvalidOperationException("The real image source generation is absent.");
        // Retain this browser even if native loading fails before its lifetime becomes visible.
        var current = new TextureExpansionCase(directory, browser, source);
        _textureExpansionCase = current;
        await LoadTextureExpansionFolderAsync(directory, snapshot);
        current.Lifetime = GetField<object>(_textureExpansionTab!, "_source");
        current.Cancellation = GetField<CancellationTokenSource>(_textureExpansionTab!, "_scanCts");
        RequireTexture(GetNullableField(_textureExpansionTab!, "_sourceReady") is true
            && ReferenceEquals(GetField<BrowserLease>(current.Lifetime, "_sourceLease").Snapshot, snapshot)
            && TextureItems().Count == 0, "The actual native empty-folder load did not publish its real frozen source.");
        return current;
    }

    /// <summary>Resolves only the real two-argument loader, preserving its original synchronous failure.</summary>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "The exact generation-aware internal overload is selected only by this native probe; the path-only overload is never admitted.")]
    private Task LoadTextureExpansionFolderAsync(string path, BrowserSnapshot snapshot)
    {
        try
        {
            var method = typeof(TextureTab).GetMethod("LoadExploreFolderAsync", BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null, types: [typeof(string), typeof(BrowserSnapshot)], modifiers: null)
                ?? throw new MissingMethodException(typeof(TextureTab).FullName, "LoadExploreFolderAsync(string, BrowserSnapshot)");
            return (Task)method.Invoke(_textureExpansionTab, [path, snapshot])!;
        }
        catch (TargetInvocationException error) when (error.InnerException is { } original)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(original);
            throw;
        }
    }

    /// <summary>Writes one new tiny file and attaches its real borrowed folder cursor to one original row.</summary>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "Only the fixed internal Format property is initialized for an original probe-authored row; actual decoding and ownership remain unchanged.")]
    private TextureExpansionRow AddTextureExpansionRow(TextureExpansionCase current, string name, byte[] bytes, string format = "StandardImage")
    {
        RequireTexture(bytes.Length <= 128, "The authored image fixture exceeds its declared tiny bound.");
        var path = Path.Combine(current.Directory, name);
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { output.Write(bytes); }
        _textureExpansionFiles.Add(path);
        _textureExpansionFixtureHashes.Add(path, Convert.ToHexString(SHA256.HashData(bytes)));
        var reference = new AssetReference(current.Source.Id, name);
        var control = new TextureReadControl(current.Source, reference, bytes[0], current.Cancellation.Token);
        _textureExpansionReleases.Add(control.Release);
        var asset = new TextureExpansionAsset(control, name);
        var parent = new PsxFileEntry { FileName = name, RelativePath = name, Source = asset, TextureCount = 0, HasTextures = true };
        var property = typeof(PsxFileEntry).GetProperty("Format", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(PsxFileEntry).FullName, "Format");
        property.SetValue(parent, Enum.Parse(property.PropertyType, format));
        var row = new TextureExpansionRow(parent, control);
        current.Rows.Add(row);
        GetField<IList>(_textureExpansionTab!, "_parentFiles").Add(parent);
        TextureItems().Add(parent);
        return row;
    }

    private Task PublishTextureExpansionRowsAsync(TextureExpansionCase current) =>
        (Task)Invoke(GetField<object>(_textureExpansionTab!, "_browser"), "ReplaceItemsAsync",
            current.Rows.Select(row => row.Row).ToList(), current.Lifetime)!;

    private Task ResetTextureExpansionAsync() => (Task)Invoke(_textureExpansionTab!, "ResetExploreAsync")!;
    private Task TextureExpansionTask() => GetField<Task>(_textureExpansionTab!, "_expandTask");
    private IList TextureItems() => GetField<IList>(_textureExpansionTab!, "_items");
    private INotifyCollectionChanged TextureChanges() => (INotifyCollectionChanged)TextureItems();
    private void ExpandTextureRow(PsxFileEntry row) => Invoke(_textureExpansionTab!, "ExpandCollapse_Click", new Button { Tag = row }, new RoutedEventArgs());
    private void CollapseTextureRow(PsxFileEntry row) => Invoke(_textureExpansionTab!, "CollapseEntry", row);
    private object[] CaptureTextureChecks() => ((IEnumerable)Invoke(GetField<object>(_textureExpansionTab!, "_browser"), "CaptureChecked")!).Cast<object>().ToArray();

    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "The fixed CachedChildren property is observed read-only to distinguish actual decoder assignment from later native publication.")]
    private static List<PsxTextureEntry>? CacheTextureChildren(PsxFileEntry row) =>
        (List<PsxTextureEntry>?)typeof(PsxFileEntry).GetProperty("CachedChildren", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(row);

    /// <summary>Uses the actual native selection and waits for its real selected-preview result.</summary>
    private async Task FocusTextureExpansionRowAsync(TextureExpansionRow row)
    {
        var browser = GetField<object>(_textureExpansionTab!, "_browser");
        var gallery = (ThumbnailGallery)_textureExpansionTab!.FindName("TextureGallery");
        var tile = Invoke(browser, "GetTile", row.Row)!;
        ((ListViewBase)gallery.FindName("Tiles")).SelectedItem = tile;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if ((bool)Invoke(browser, "IsFocused", row.Row)!
                && GetField<IReadOnlyList<DecodedImage>>(_textureExpansionTab, "_previewImages").Count > 0)
            {
                await DrainDispatcherAsync();
                return;
            }
            await Task.Delay(1);
        }
        throw new TimeoutException("The actual selected texture preview did not publish within its bounded witness.");
    }

    private static bool SameTextureReferences(object[] left, object[] right) =>
        left.Length == right.Length && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

    private static void RequireTexture(bool value, string message)
    {
        if (!value) { throw new InvalidOperationException(message); }
    }

    /// <summary>Reads the real original folder occurrence without the controlled expansion cursor.</summary>
    private static async Task<bool> CanReadTextureFixtureAsync(TextureExpansionCase current, TextureExpansionRow row)
    {
        try
        {
            await using var input = await current.Source.OpenReadAsync(row.Control.Reference, CancellationToken.None);
            return input.ReadByte() == row.Control.FirstByte;
        }
        catch (ObjectDisposedException) { return false; }
    }

    /// <summary>Finds exact original exceptions retained by the real operation, including contextual cleanup links.</summary>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "Only the fixed retained-failure tuple Item2 is read to verify original exception identity; no retirement state is altered.")]
    private static bool RetainedTextureFailureContains(IList retained, Exception original)
    {
        foreach (var item in retained)
        {
            var error = (Exception?)item.GetType().GetField("Item2")?.GetValue(item);
            if (error is not null && ContainsTextureFailure(error, original)) { return true; }
        }
        return false;
    }

    private static bool ContainsTextureFailure(Exception error, Exception expected)
    {
        var pending = new Queue<Exception>();
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        pending.Enqueue(error);
        while (pending.TryDequeue(out var current))
        {
            if (!visited.Add(current)) { continue; }
            if (ReferenceEquals(current, expected)) { return true; }
            if (current.InnerException is { } inner) { pending.Enqueue(inner); }
            if (current is AggregateException aggregate)
            {
                foreach (var child in aggregate.InnerExceptions) { pending.Enqueue(child); }
            }
            foreach (var value in current.Data.Values)
            {
                if (value is Exception contextual) { pending.Enqueue(contextual); }
            }
        }
        return false;
    }

    /// <summary>Unblocks every probe-created read/continuation/action without releasing production owners.</summary>
    private void ReleaseTextureExpansionReads()
    {
        foreach (var release in _textureExpansionReleases)
        {
            try { release(); }
            catch (Exception error) { _textureExpansionReleaseFailures.Add(error); }
        }
    }

    /// <summary>Drains real owners before restoring settings and deleting only exact authored fixture files.</summary>
    private async Task CleanupTextureExpansionAsync()
    {
        ReleaseTextureExpansionReads();
        List<Exception> failures = [.. _textureExpansionReleaseFailures];
        var retired = false;
        try
        {
            if (_textureExpansionCase is { } current) { await current.Browser.DisposeAsync(); }
            if (_textureExpansionTab is not null)
            {
                if (GetNullableField(_textureExpansionTab, "_disposeTask") is Task disposal)
                {
                    // Join the actual permanent-disposal result without touching already disposed native controls.
                    await disposal;
                }
                else
                {
                    // Explicit cleanup retries precede the tab's cached permanent-disposal task.
                    await ResetTextureExpansionAsync();
                    await _textureExpansionTab.DisposeAsync();
                }
                RequireTexture(GetNullableField(_textureExpansionTab, "_source") is null
                    && !GetField<RetainedWorkflowOperation>(_textureExpansionTab, "_expandInputs").IsBusy,
                    "The image expansion tab still retains active readers.");
            }
            retired = true;
        }
        catch (Exception error) { failures.Add(error); }
        if (retired)
        {
            try
            {
                _textureExpansionLocalization?.Dispose();
                if (_textureExpansionSettingsRedirected)
                {
                    SetAudioSettingsStorage(null);
                    _textureExpansionSettingsRedirected = false;
                }
                foreach (var path in _textureExpansionFiles) { File.Delete(path); }
                foreach (var directory in _textureExpansionDirectories) { Directory.Delete(directory); }
                File.Delete(Path.Combine(_fixtureDirectory, "image-expansion-settings.json"));
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) { throw new AggregateException("Image expansion probe cleanup failed; unretired fixtures/settings are retained.", failures); }
    }

    /// <summary>A real frozen source generation and only its original probe-authored rows.</summary>
    private sealed class TextureExpansionCase(string directory, BrowserSession browser, FolderAssetSource source)
    {
        internal string Directory { get; } = directory;
        internal BrowserSession Browser { get; } = browser;
        internal FolderAssetSource Source { get; } = source;
        internal object Lifetime { get; set; } = null!;
        internal CancellationTokenSource Cancellation { get; set; } = null!;
        internal List<TextureExpansionRow> Rows { get; } = [];
    }

    private sealed record TextureExpansionRow(PsxFileEntry Row, TextureReadControl Control);

    /// <summary>Controls only cursors opened with the actual expansion token; ordinary thumbnail cursors remain real.</summary>
    private sealed class TextureReadControl(FolderAssetSource source, AssetReference reference, byte firstByte, CancellationToken expansionToken)
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal FolderAssetSource Source { get; } = source;
        internal AssetReference Reference { get; } = reference;
        internal CancellationToken ExpansionToken { get; } = expansionToken;
        internal byte FirstByte { get; } = firstByte;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool HoldRead { get; set; }
        internal bool ForwardOnly { get; set; }
        internal Exception? ReadFailure { get; set; }
        internal int DisposeFailures { get; set; }
        internal IOException DisposeFailure { get; } = new("Original controlled image cursor close failure.");
        internal int ExpansionOpens;
        internal int LegacyByteReads;
        internal int WorkerThread;
        internal int DisposeAttempts;
        internal int DisposeSuccesses;
        internal bool SourceReadableBeforeDependencyClose;
        internal void Release() => _release.TrySetResult();
        internal void BeforeRead()
        {
            Interlocked.CompareExchange(ref WorkerThread, Environment.CurrentManagedThreadId, 0);
            Entered.TrySetResult();
            if (HoldRead && !_release.Task.Wait(TimeSpan.FromSeconds(5), CancellationToken.None))
            {
                throw new TimeoutException("The controlled original image read was not released.");
            }
            if (ReadFailure is { } failure) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure); }
        }
    }

    /// <summary>Borrows original folder bytes; never substitutes decoded children or manufactures retirement markers.</summary>
    private sealed class TextureExpansionAsset(TextureReadControl control, string name) : AssetSource
    {
        public override string DisplayName => name;
        public override string EntryName => name;
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = control.Source.OpenReadAsync(control.Reference, cancellationToken).AsTask().GetAwaiter().GetResult();
            var expansion = cancellationToken == control.ExpansionToken;
            if (expansion) { Interlocked.Increment(ref control.ExpansionOpens); }
            return new TextureExpansionCursor(original, control, expansion);
        }
        public override byte[] ReadBytes()
        {
            Interlocked.Increment(ref control.LegacyByteReads);
            using var input = control.Source.OpenReadAsync(control.Reference, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            using var output = new MemoryStream();
            input.CopyTo(output);
            return output.ToArray();
        }
        public override bool CompanionExists(string nameWithExtension) => false;
        public override byte[]? TryReadCompanion(string nameWithExtension) => null;
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null) => null;
    }

    /// <summary>A caller-owned real cursor with deterministic read and exact once-retained disposal failures.</summary>
    private sealed class TextureExpansionCursor(Stream original, TextureReadControl control, bool expansion) : Stream
    {
        public override bool CanRead => original.CanRead;
        public override bool CanSeek => original.CanSeek && !(expansion && control.ForwardOnly);
        public override bool CanWrite => false;
        public override long Length => CanSeek ? original.Length : throw new NotSupportedException();
        public override long Position { get => CanSeek ? original.Position : throw new NotSupportedException(); set { if (!CanSeek) { throw new NotSupportedException(); } original.Position = value; } }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (expansion) { control.BeforeRead(); }
            return original.Read(buffer);
        }
        public override int ReadByte() { Span<byte> value = stackalloc byte[1]; return Read(value) == 0 ? -1 : value[0]; }
        public override long Seek(long offset, SeekOrigin origin) => CanSeek ? original.Seek(offset, origin) : throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (expansion)
                {
                    var attempt = Interlocked.Increment(ref control.DisposeAttempts);
                    if (attempt <= control.DisposeFailures) { throw control.DisposeFailure; }
                    using var witness = control.Source.OpenReadAsync(control.Reference, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    control.SourceReadableBeforeDependencyClose = witness.ReadByte() == control.FirstByte;
                    Interlocked.Increment(ref control.DisposeSuccesses);
                }
                original.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Forwards the native context, holding only a continuation whose real decoder has assigned its cache.</summary>
    private sealed class TextureCacheContinuationGate(SynchronizationContext original, Func<bool> cacheAssigned) : SynchronizationContext
    {
        private readonly object _gate = new();
        private readonly List<(SendOrPostCallback Callback, object? State)> _pending = [];
        private bool _released;
        internal TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                if (!_released && cacheAssigned())
                {
                    _pending.Add((d, state));
                    Held.TrySetResult();
                    return;
                }
            }
            original.Post(d, state);
        }
        internal void Release()
        {
            (SendOrPostCallback Callback, object? State)[] pending;
            lock (_gate) { _released = true; pending = [.. _pending]; _pending.Clear(); }
            List<Exception> failures = [];
            foreach (var item in pending)
            {
                try { original.Post(item.Callback, item.State); }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count > 0) { throw new AggregateException("The native cache-continuation dispatcher rejected release.", failures); }
        }
    }

    /// <summary>Authors an independent CRC-valid indexed PNG with red/green pixels and authored alpha.</summary>
    private static byte[] TexturePng()
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Chunk("IHDR"u8, [0, 0, 0, 2, 0, 0, 0, 1, 1, 3, 0, 0, 0]);
        Chunk("PLTE"u8, [255, 0, 0, 0, 255, 0]);
        Chunk("tRNS"u8, [0, 128]);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true)) { zlib.Write([0, 0x40]); }
        Chunk("IDAT"u8, compressed.ToArray());
        Chunk("IEND"u8, []);
        return output.ToArray();

        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> value = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(value, data.Length);
            output.Write(value); output.Write(type); output.Write(data);
            var crc = uint.MaxValue;
            foreach (var item in type) { Update(item); }
            foreach (var item in data) { Update(item); }
            BinaryPrimitives.WriteUInt32BigEndian(value, ~crc);
            output.Write(value);
            void Update(byte item)
            {
                crc ^= item;
                for (var bit = 0; bit < 8; bit++) { crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0); }
            }
        }
    }

    private static byte[] TextureBmp()
    {
        var data = new byte[70];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(2), 70);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 62);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(28), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(34), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(46), 2);
        new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }.CopyTo(data, 54);
        return data;
    }

    private static byte[] TextureGif() => Convert.FromBase64String("R0lGODlhAgABAIEAAP8AAAD/AAAAAAAAACH5BAEAAAAALAAAAAACAAEAAAgFAAEECAgAOw==");

    private static byte[] TexturePvr()
    {
        var data = new byte[24];
        "PVRT"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 16);
        data[8] = 1; data[9] = 9;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 0xF800);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), 0x07E0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 0x001F);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 0xFFFF);
        return data;
    }
}
