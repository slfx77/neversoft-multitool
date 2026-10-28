using System.Collections;
using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Workflows;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Qualifies optional audio root retirement through the actual native tab and lifetime owner.</summary>
internal sealed partial class VideoBrowserRetirementProbe
{
    private AudioConverterTab? _audioTab;
    private LocalizationController? _audioLocalization;
    private MediaInputLease? _audioHeldLease;
    private bool _audioSettingsRedirected;

    /// <summary>Runs bounded source and conversion-retirement scenarios with isolated settings and no audio decoding.</summary>
    /// <returns>Completion after actual loading, held lease/reentry, failed close, independent roots and explicit retry.</returns>
    private async Task CheckAudioSourceRetirementAsync()
    {
        var directory = Path.Combine(_fixtureDirectory, "audio-source");
        Directory.CreateDirectory(directory);
        SetAudioSettingsStorage(Path.Combine(_fixtureDirectory, "audio-settings.json"));
        _audioSettingsRedirected = true;
        _audioLocalization = new LocalizationController(new DisplayLanguage(ExploreStrings.Create));
        _audioTab = new AudioConverterTab();
        var status = new WorkflowStatusController(["AudioProbe"], action =>
        {
            if (DispatcherQueue.HasThreadAccess)
            {
                action();
            }
            else if (!DispatcherQueue.TryEnqueue(() => action()))
            {
                throw new InvalidOperationException("The audio status dispatcher rejected its callback.");
            }
        }, static _ => { }, () => _closing);
        var services = new WindowWorkflowServices(this, _audioLocalization,
            static _ => { }, static (_, _) => { }, static (_, _) => { });
        Invoke(_audioTab, "ConfigureStatus", new ScopedWindowWorkflowServices(services,
            status.CreateReporter("AudioProbe", () => !_closing), static (_, _) => { },
            static error => WorkflowStatusMessage.Raw(error.Message)));
        _host.Content = _audioTab;
        await DrainDispatcherAsync();
        Invoke(_audioTab, "ConfigureMediaDecoders", CreateProductionDecoders());
        Invoke(_audioTab, "ConfigureThumbnailCache", new ApplicationThumbnailCache(
            "NmtAudioRetirementProbe", Path.Combine(_fixtureDirectory, "audio-cache")));
        await (Task)Invoke(_audioTab, "InitializeBrowserAsync", _audioLocalization)!;

        _browser = new BrowserSession();
        var firstSource = new FolderAssetSource(directory);
        await _browser.ReplaceAsync(firstSource);
        var first = _browser.Current ?? throw new InvalidOperationException("The audio generation is absent.");
        await LoadAudioAsync(directory, first);
        var firstRoot = GetField<object>(_audioTab, "_source");
        Check("audio-actual-empty-folder-generation-published",
            GetNullableField(_audioTab, "_sourceReady") is true
            && ReferenceEquals(GetField<BrowserLease>(firstRoot, "_sourceLease").Snapshot, first)
            && GetField<IList>(_audioTab, "_parentFiles").Count == 0);

        // Add the borrowed-read witness only AFTER the actual empty scan. No synthetic file is decoded.
        var input = Path.Combine(directory, "held.input");
        await File.WriteAllBytesAsync(input, new byte[] { 0x56, 0x49, 0x44, 0x31 });
        var firstReference = new AssetReference(firstSource.Id, "held.input");
        _audioHeldLease = (MediaInputLease)Invoke(firstRoot, "AcquireLease")!;
        await _browser.DisposeAsync();
        await CheckAudioSynchronousResetAsync();
        Check("audio-real-held-lease-keeps-original-readable-after-reset",
            first.CancellationToken.IsCancellationRequested && await CanOpenAsync(firstSource, firstReference));
        await _audioHeldLease.DisposeAsync();
        _audioHeldLease = null;
        Check("audio-held-lease-release-retires-original", !await CanOpenAsync(firstSource, firstReference));
        File.Delete(input);

        _browser = new BrowserSession();
        var oldSource = new FolderAssetSource(directory);
        await _browser.ReplaceAsync(oldSource);
        var oldSnapshot = _browser.Current ?? throw new InvalidOperationException("The second audio generation is absent.");
        await LoadAudioAsync(directory, oldSnapshot);
        await File.WriteAllBytesAsync(input, new byte[] { 0x56, 0x49, 0x44, 0x31 });
        var oldReference = new AssetReference(oldSource.Id, "held.input");
        var oldRoot = GetField<object>(_audioTab, "_source");
        var oldFirst = new ProbeOwner(failOnce: true);
        var oldSecond = new ProbeOwner(failOnce: true);
        SetField(oldRoot, "_inputOwner", new MediaInputOwner(oldFirst, oldSecond,
            GetField<MediaInputOwner>(oldRoot, "_inputOwner")));
        var tempDirectory = GetField<string>(_audioTab, "_tempDir");
        Directory.CreateDirectory(tempDirectory);
        var sentinel = Path.Combine(tempDirectory, "retirement-probe.input");
        await File.WriteAllBytesAsync(sentinel, new byte[] { 0x56, 0x49, 0x44, 0x31 });
        await ExpectFailureAsync(ResetAudioAsync(), oldFirst.Failure);
        Check("audio-first-failed-root-not-retried-or-temp-deleted",
            oldFirst.Attempts == 1 && oldSecond.Attempts == 0 && AudioRootsPending()
            && File.Exists(sentinel) && await CanOpenAsync(oldSource, oldReference));

        var freshSource = new FolderAssetSource(directory);
        await _browser.ReplaceAsync(freshSource);
        var fresh = _browser.Current ?? throw new InvalidOperationException("The fresh audio generation is absent.");
        var freshReference = new AssetReference(freshSource.Id, "held.input");
        // Normal LoadSource intentionally blocks on failed old retirement. Inject only a REAL fresh
        // lifetime, frozen by its actual methods, to isolate the reset's independent-root contract.
        var freshRoot = PublishAudioRoot(directory, fresh);
        var freshFailure = new ProbeOwner(failOnce: true);
        SetField(freshRoot, "_inputOwner", new MediaInputOwner(freshFailure,
            GetField<MediaInputOwner>(freshRoot, "_inputOwner")));
        await _browser.DisposeAsync();
        var independentAttempt = ResetAudioAsync();
        await ExpectFailureAsync(independentAttempt, oldSecond.Failure);
        Check("audio-old-failed-and-fresh-roots-attempted-independently-once",
            oldFirst.Attempts == 2 && oldSecond.Attempts == 1 && freshFailure.Attempts == 1
            && independentAttempt.Exception!.Flatten().InnerExceptions.Contains(freshFailure.Failure)
            && AudioRootsPending() && File.Exists(sentinel)
            && await CanOpenAsync(oldSource, oldReference) && await CanOpenAsync(freshSource, freshReference));

        await ResetAudioAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check("audio-explicit-retry-closes-roots-once-before-temp-deletion",
            oldFirst.Attempts == 2 && oldSecond.Attempts == 2 && freshFailure.Attempts == 2
            && oldFirst.Successes == 1 && oldSecond.Successes == 1 && freshFailure.Successes == 1
            && !AudioRootsPending() && GetNullableField(_audioTab, "_source") is null
            && !await CanOpenAsync(oldSource, oldReference) && !await CanOpenAsync(freshSource, freshReference)
            && !Directory.Exists(tempDirectory));

        await CheckAudioConversionRetirementAsync();
    }

    /// <summary>Observes a synchronous native callback without throwing or awaiting across the native ABI.</summary>
    /// <returns>Completion only if every observed callback reentered before the outer call returned and joined its exact task.</returns>
    private async Task CheckAudioSynchronousResetAsync()
    {
        var tab = _audioTab ?? throw new InvalidOperationException("The actual audio tab is absent.");
        var button = (Button)tab.FindName("ConvertButton");
        button.IsEnabled = true;
        Check("audio-native-reentry-witness-armed", button.IsEnabled);
        var calls = 0;
        var outerReturned = false;
        var allBeforeReturn = true;
        var allSameTask = true;
        Task? reentrant = null;
        Exception? callbackFailure = null;
        var registration = button.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, _) =>
        {
            calls++;
            allBeforeReturn &= !outerReturned;
            try
            {
                var joined = ResetAudioAsync();
                if (reentrant is null)
                {
                    reentrant = joined;
                }
                else
                {
                    allSameTask &= ReferenceEquals(reentrant, joined);
                }
            }
            catch (Exception error)
            {
                callbackFailure ??= error;
            }
        });
        try
        {
            var outer = ResetAudioAsync();
            outerReturned = true;
            await outer.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                Check("audio-synchronous-native-reset-reentry-joins-published-marker",
                    calls >= 1 && allBeforeReturn && allSameTask && callbackFailure is null
                    && ReferenceEquals(outer, reentrant));
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException(
                    $"Audio reset reentry witness: callbacks={calls}; allBeforeReturn={allBeforeReturn}; "
                    + $"allSameTask={allSameTask}; "
                    + $"callbackFailure={callbackFailure?.ToString() ?? "none"}; sameTask={ReferenceEquals(outer, reentrant)}.",
                    error);
            }
        }
        finally
        {
            button.UnregisterPropertyChangedCallback(Control.IsEnabledProperty, registration);
        }
    }

    /// <summary>Uses the production folder-load entry, including its configured status and browser presentation.</summary>
    private Task LoadAudioAsync(string directory, BrowserSnapshot snapshot) =>
        (Task)Invoke(_audioTab!, "LoadSourceAsync", directory, snapshot, false)!;

    /// <summary>Returns the exact production reset marker for overlap and reentry observations.</summary>
    private Task ResetAudioAsync() => (Task)Invoke(_audioTab!, "ResetExploreAsync")!;

    /// <summary>Observes only actual pending ownership, without changing its registry or retry policy.</summary>
    private bool AudioRootsPending() => GetField<RetainedAsyncDisposal>(_audioTab!, "_retiredSources").HasPending
        || GetField<IList>(_audioTab!, "_pendingSourceRetirements").Count != 0;

    /// <summary>Publishes one real frozen lifetime solely for the independent-root reducer witness.</summary>
    private object PublishAudioRoot(string directory, BrowserSnapshot snapshot)
    {
        var lifetimeType = typeof(AudioConverterTab).Assembly.GetType(
            "NeversoftMultitool.Core.Formats.Archives.ExploreSourceLifetime", throwOnError: true)!;
        var constructor = lifetimeType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, [typeof(BrowserSnapshot)], modifiers: null)
            ?? throw new MissingMethodException(lifetimeType.FullName, ".ctor");
        var lifetime = constructor.Invoke([snapshot]);
        SetField(_audioTab!, "_source", lifetime); // Retain before any subsequent setup can fail.
        Invoke(lifetime, "ValidateScanSource", directory, true);
        Invoke(lifetime, "CompleteScan");
        return lifetime;
    }

    /// <summary>Uses the existing application test-storage seam before construction and after settled tab disposal.</summary>
    /// <param name="path">The exact owned settings file, or null to restore the ordinary application store.</param>
    private static void SetAudioSettingsStorage(string? path)
    {
        var settingsType = typeof(AudioConverterTab).Assembly.GetType(
            "NeversoftMultitool.Core.Settings.UserSettings", throwOnError: true)!;
        var method = settingsType.GetMethod("OverrideStorageForTesting", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(settingsType.FullName, "OverrideStorageForTesting");
        try { method.Invoke(null, [path, null]); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
    }

    /// <summary>Explicitly releases probe-held leases and actual tab resources before nonrecursive fixture cleanup.</summary>
    private async Task CleanupAudioAsync()
    {
        List<Exception> failures = [];
        var browserRetired = _browser is null;
        var tabRetired = _audioTab is null;
        if (_audioHeldLease is not null)
        {
            try
            {
                await _audioHeldLease.DisposeAsync();
                _audioHeldLease = null;
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (_browser is not null)
        {
            try
            {
                await _browser.DisposeAsync();
                browserRetired = true;
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (_audioTab is not null)
        {
            // A failed scenario still owns at most two sequential once-failing prerequisites. These are
            // explicit FINALIZER cleanup attempts only; scenario assertions never receive an implicit retry.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await _audioTab.DisposeAsync();
                    tabRetired = true;
                    break;
                }
                catch (Exception error) { failures.Add(error); }
            }
            try
            {
                if (AudioRootsPending() || GetNullableField(_audioTab, "_source") is not null)
                {
                    tabRetired = false;
                    failures.Add(new InvalidOperationException("Audio roots remain owned; fixture deletion is forbidden."));
                }
            }
            catch (Exception error) { tabRetired = false; failures.Add(error); }
        }
        try { _audioLocalization?.Dispose(); }
        catch (Exception error) { failures.Add(error); }
        if (tabRetired && _audioSettingsRedirected)
        {
            try
            {
                SetAudioSettingsStorage(null);
                _audioSettingsRedirected = false;
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (tabRetired && browserRetired && _audioHeldLease is null && !_audioSettingsRedirected)
        {
            try
            {
                var sourceDirectory = Path.Combine(_fixtureDirectory, "audio-source");
                File.Delete(Path.Combine(sourceDirectory, "held.input"));
                if (Directory.Exists(sourceDirectory))
                {
                    Directory.Delete(sourceDirectory);
                }
                var cacheDirectory = Path.Combine(_fixtureDirectory, "audio-cache");
                if (Directory.Exists(cacheDirectory))
                {
                    Directory.Delete(cacheDirectory);
                }
                File.Delete(Path.Combine(_fixtureDirectory, "audio-settings.json"));
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Audio probe cleanup failed.", failures);
        }
    }
}
