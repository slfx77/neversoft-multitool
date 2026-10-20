using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Runs the optional bitmap checks in the existing native window, fixture, deadline, and receipt.</summary>
internal sealed partial class VideoBrowserRetirementProbe
{
    private readonly TaskCompletionSource _bitmapJobRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BitmapConverterTab? _bitmapTab;
    private LocalizationController? _bitmapLocalization;
    private RetainedWorkflowOperation? _bitmapJob;
    private Task? _bitmapJobTask;

    /// <summary>Exercises real tab reset without substituting its retirement reducer or processing private corpus.</summary>
    /// <param name="input">The unchanged four-byte fixture, ignored by the actual empty bitmap-folder scan.</param>
    /// <returns>Completion after generation replacement, an early native fault, explicit retries, and a held input job.</returns>
    /// <remarks>
    /// The controlled native property callback must propagate the original failure. Its Windows ABI behavior is
    /// deliberately unqualified until this mode runs; a transformed, swallowed, or fatal failure is not a pass.
    /// The held job exercises the production input-owner boundary, not bitmap decoding or an exported image.
    /// </remarks>
    private async Task CheckBitmapSourceRetirementAsync(string input)
    {
        _bitmapLocalization = new LocalizationController(new DisplayLanguage(ExploreStrings.Create));
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_root, _bitmapLocalization);
        _bitmapTab = new BitmapConverterTab();
        _host.Content = _bitmapTab;
        await DrainDispatcherAsync();
        _browser = new BrowserSession();
        var original = new FolderAssetSource(_fixtureDirectory);
        var reference = new AssetReference(original.Id, Path.GetFileName(input));
        await _browser.ReplaceAsync(original);
        var first = _browser.Current ?? throw new InvalidOperationException("The first bitmap generation is absent.");
        await LoadBitmapAsync(first);
        var lifetime = GetField<object>(_bitmapTab, "_source");
        Check("bitmap-actual-folder-generation-published",
            ReferenceEquals(GetField<BrowserLease>(lifetime, "_sourceLease").Snapshot, first)
            && GetNullableField(_bitmapTab, "_sourceReady") is true);

        // FolderAssetSource is sealed and the scanner requires that concrete type. Keep the actual load
        // and source lease, wrapping only its existing ordered owner with one controlled prerequisite.
        var prerequisite = new ProbeOwner(failOnce: true);
        SetField(lifetime, "_inputOwner", new MediaInputOwner(prerequisite,
            GetField<MediaInputOwner>(lifetime, "_inputOwner")));
        await CheckBitmapEarlyFailureAsync(prerequisite);
        var replacement = new FolderAssetSource(_fixtureDirectory);
        var replacementReference = new AssetReference(replacement.Id, Path.GetFileName(input));
        await _browser.ReplaceAsync(replacement);
        var second = _browser.Current ?? throw new InvalidOperationException("The replacement generation is absent.");
        Check("bitmap-replacement-cancels-only-old-generation",
            first.CancellationToken.IsCancellationRequested && !second.CancellationToken.IsCancellationRequested
            && second.Generation > first.Generation);
        Check("bitmap-early-failure-retains-original-source", await CanOpenAsync(original, reference));
        await ExpectFailureAsync(ResetBitmapAsync(), prerequisite.Failure);
        Check("bitmap-first-cleanup-failure-is-not-retried-implicitly",
            prerequisite.Attempts == 1 && prerequisite.Successes == 0 && await CanOpenAsync(original, reference));
        await ResetBitmapAsync();
        Check("bitmap-explicit-reset-retries-source-last",
            prerequisite.Attempts == 2 && prerequisite.Successes == 1 && !await CanOpenAsync(original, reference));
        await LoadBitmapAsync(second);
        var current = GetField<object>(_bitmapTab, "_source");
        Check("bitmap-next-generation-published",
            !ReferenceEquals(current, lifetime)
            && ReferenceEquals(GetField<BrowserLease>(current, "_sourceLease").Snapshot, second)
            && GetNullableField(_bitmapTab, "_sourceReady") is true);
        await CheckBitmapActiveJobAsync(current, replacement, replacementReference, second);
    }

    /// <summary>Fails the real frame selector before reset reaches its source cleanup stage, then removes the fault.</summary>
    /// <param name="prerequisite">The actual ordered prerequisite whose first cleanup must not yet run.</param>
    /// <returns>Completion only after the original native callback failure reaches the real reset task.</returns>
    private async Task CheckBitmapEarlyFailureAsync(ProbeOwner prerequisite)
    {
        var tab = _bitmapTab ?? throw new InvalidOperationException("The actual bitmap tab is absent.");
        var preview = (ImagePreviewControl)tab.FindName("BitmapPreview");
        preview.SetFrames([new ImageFrameOption(0), new ImageFrameOption(1)]);
        var selector = (ComboBox)preview.FindName("FrameCombo");
        var failure = new InvalidOperationException("Controlled native bitmap frame-clear failure.");
        var calls = 0;
        var registration = selector.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, (_, _) =>
        {
            calls++;
            throw failure;
        });
        try
        {
            await ExpectFailureAsync(ResetBitmapAsync(), failure);
            Check("bitmap-early-native-failure-precedes-source-cleanup",
                calls == 1 && prerequisite.Attempts == 0 && GetNullableField(tab, "_source") is null
                && GetNullableField(tab, "_sourceReady") is false);
        }
        finally
        {
            selector.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, registration);
        }
    }

    /// <summary>Holds a real admitted input lease while the tab resets and its browsing generation retires.</summary>
    /// <param name="lifetime">The source owner published by the actual folder scan.</param>
    /// <param name="source">The original folder source retained by the admitted job.</param>
    /// <param name="reference">The job's exact source-qualified original fixture.</param>
    /// <param name="snapshot">The generation that must stop admitting browsing after replacement.</param>
    /// <returns>Completion after the independent action and its final source-last release finish.</returns>
    private async Task CheckBitmapActiveJobAsync(object lifetime, FolderAssetSource source, AssetReference reference,
        BrowserSnapshot snapshot)
    {
        var cancellationRequests = 0;
        var messages = new RetainedWorkflowOperationMessages("No probe action.", "Probe action drained.",
            "Probe preparation failed.", "Probe action and cleanup failed.", "Probe reporting failed.",
            "Probe cleanup retry failed.", "Probe retirement failed.");
        var job = RetainedWorkflowOperation.CreateBatchProjected(static _ => null, static () => { },
            static _ => { }, () => cancellationRequests++, messages);
        _bitmapJob = job;
        SetField(_bitmapTab!, "_conversionInputs", job);
        _bitmapJobTask = job.RunTrackedAsync(() => (MediaInputLease)(Invoke(lifetime, "AcquireLease")
            ?? throw new InvalidOperationException("The actual source did not return its input lease.")), async () =>
        {
            // The independent job must survive cancellation of the browsing snapshot.
            await _bitmapJobRelease.Task.WaitAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
            Check("bitmap-active-job-reads-original-after-reset", await CanOpenAsync(source, reference));
        });
        Check("bitmap-independent-input-job-admitted", job.IsBusy && !_bitmapJobTask.IsCompleted);
        await _browser!.DisposeAsync();
        await ResetBitmapAsync();
        Check("bitmap-reset-preserves-independent-active-job",
            snapshot.CancellationToken.IsCancellationRequested && job.IsBusy && !_bitmapJobTask.IsCompleted
            && cancellationRequests == 0 && ReferenceEquals(GetNullableField(_bitmapTab!, "_conversionInputs"), job)
            && GetNullableField(_bitmapTab!, "_source") is null && await CanOpenAsync(source, reference));
        await LoadBitmapAsync(snapshot);
        Check("bitmap-cancelled-generation-is-not-readmitted", GetNullableField(_bitmapTab!, "_source") is null);
        _bitmapJobRelease.TrySetResult();
        await _bitmapJobTask.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        await ResetBitmapAsync();
        Check("bitmap-idle-job-release-retires-final-source",
            !job.IsBusy && GetNullableField(_bitmapTab!, "_conversionInputs") is null
            && !await CanOpenAsync(source, reference));
    }

    /// <summary>Invokes the actual captured-source path, leaving scanning and publication inside the application.</summary>
    /// <param name="snapshot">The exact browser generation retained by the caller.</param>
    /// <returns>The application's folder-load task.</returns>
    private Task LoadBitmapAsync(BrowserSnapshot snapshot) =>
        (Task)(Invoke(_bitmapTab!, "LoadSourceAsync", _fixtureDirectory, snapshot, true)
            ?? throw new InvalidOperationException("Bitmap loading did not return its task."));

    /// <summary>Invokes actual reset without copying its native publication, drain, or retry stages.</summary>
    /// <returns>The application's current source-reset task.</returns>
    private Task ResetBitmapAsync() => (Task)(Invoke(_bitmapTab!, "ResetExploreAsync")
        ?? throw new InvalidOperationException("Bitmap reset did not return its task."));

    /// <summary>Releases held input work before the real tab's cleanup; no fault injection remains installed.</summary>
    /// <returns>Completion after the real admitted job and real tab have relinquished their resources.</returns>
    private async Task CleanupBitmapAsync()
    {
        _bitmapJobRelease.TrySetResult();
        List<Exception> failures = [];
        var tabRetired = _bitmapTab is null;
        try
        {
            if (_bitmapJobTask is not null)
            {
                await _bitmapJobTask;
            }
        }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (_bitmapJob is not null)
            {
                await _bitmapJob.DisposeAsync();
            }
        }
        catch (Exception error) { failures.Add(error); }
        try
        {
            if (_bitmapTab is not null)
            {
                await _bitmapTab.DisposeAsync();
                tabRetired = true;
            }
        }
        catch (Exception error) { failures.Add(error); }
        if (tabRetired && _bitmapLocalization is { } localization)
        {
            try
            {
                Slfx77.Multitool.WinUI.Localization.Localization.SetContext(_root, null);
                localization.Dispose();
                _bitmapLocalization = null;
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Bitmap probe cleanup failed.", failures);
        }
    }
}
