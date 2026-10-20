using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Browsing;
using Slfx77.Multitool.WinUI.Images;
using Windows.Graphics;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Exercises actual NMT video-presentation retirement with real XAML controls, loaders, and browser leases.</summary>
/// <remarks>
/// Reflection only reaches the internal presentation and injects controlled owners; retirement logic is never copied.
/// An external process deadline is still required to distinguish a hung native dispatcher from successful acceptance.
/// </remarks>
internal sealed partial class VideoBrowserRetirementProbe : Window, IAsyncDisposable
{
    private static readonly JsonSerializerOptions ReceiptOptions = new() { WriteIndented = true };
    private static readonly Type PresentationType = typeof(SfdFileEntry).Assembly.GetType(
        "NeversoftMultitool.VideoBrowserPresentation", throwOnError: true)!;
    private readonly string _receipt;
    private readonly bool _bitmapReset;
    private readonly bool _audioReset;
    private readonly bool _imageExpansion;
    private readonly string _fixtureDirectory;
    private readonly Grid _root = new() { Padding = new Thickness(24), RowSpacing = 12 };
    private readonly TextBlock _state = new() { Text = "Checking video browser retirement." };
    private readonly ContentControl _host = new();
    private readonly List<Observation> _observations = [];
    private readonly List<PresentationFixture> _presentations = [];
    private HeldDecoder? _heldDecoder;
    private BrowserSession? _browser;
    private bool _closing;

    /// <summary>Reserves new bounded evidence and mounts the shared native controls without loading user settings.</summary>
    /// <param name="receipt">A new JSON file in an existing evidence directory.</param>
    /// <param name="bitmapReset">Selects only the bounded bitmap-tab checks; the default video assertions are unchanged.</param>
    /// <param name="audioReset">Selects the optional real audio-tab source-retirement checks.</param>
    /// <param name="imageExpansion">Selects standard-image expansion subcoverage; snapshot fault injection remains open.</param>
    internal VideoBrowserRetirementProbe(string receipt, bool bitmapReset = false, bool audioReset = false,
        bool imageExpansion = false)
    {
        var optionalModes = (bitmapReset ? 1 : 0) + (audioReset ? 1 : 0) + (imageExpansion ? 1 : 0);
        if (optionalModes > 1)
        {
            throw new ArgumentException("Only one optional probe mode may be selected.");
        }
        _receipt = receipt;
        _bitmapReset = bitmapReset;
        _audioReset = audioReset;
        _imageExpansion = imageExpansion;
        _fixtureDirectory = receipt + ".fixture";
        using var reservation = File.Open(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(_state);
        Grid.SetRow(_host, 1);
        _root.Children.Add(_host);
        Content = _root;
        Title = bitmapReset ? "NMT bitmap source retirement probe" : "NMT video browser retirement probe";
        if (audioReset)
        {
            Title = "NMT audio source retirement probe";
            _state.Text = "Checking audio source retirement.";
        }
        if (imageExpansion)
        {
            Title = "NMT standard-image expansion probe";
            _state.Text = "Checking standard-image expansion subcoverage.";
        }
        AutomationProperties.SetAutomationId(_state, "VideoRetirement.State");
        AutomationProperties.SetAutomationId(_host, "VideoRetirement.Presentation");
        AppWindow.Resize(new SizeInt32(720, 480));
        _root.Loaded += OnLoaded;
        Closed += OnClosed;
    }

    /// <summary>Whether all checks, input preservation, and owned-resource cleanup completed before normal closure.</summary>
    internal bool Succeeded { get; private set; }

    /// <summary>Runs once after XAML provides the actual native dispatcher and a mounted root.</summary>
    /// <param name="sender">The native root.</param>
    /// <param name="args">The first loaded notification.</param>
    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _root.Loaded -= OnLoaded;
        Exception? failure = null;
        try
        {
            await RunAsync().WaitAsync(TimeSpan.FromSeconds(40));
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            _heldDecoder?.Release();
            _bitmapJobRelease.TrySetResult();
            if (_imageExpansion)
            {
                ReleaseTextureExpansionReads();
            }
            try
            {
                await DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception cleanupError)
            {
                failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
            }
            Succeeded = failure is null && !_closing && _observations.All(observation => observation.Passed);
            var imageSubcoveragePassed = _imageExpansion && Succeeded && _observations.Count == 10;
            if (_imageExpansion)
            {
                // Measured behavior and cleanup determine the exit code; coverage is reported separately.
                Succeeded = imageSubcoveragePassed;
            }
            var receiptStatus = Succeeded ? "passed" : "failed";
            var actualPresentation = _bitmapReset ? typeof(BitmapConverterTab).FullName : PresentationType.FullName;
            var scope = _bitmapReset
                ? "Actual bitmap-tab empty-folder generation, controlled native reset failure, explicit cleanup retry, and held input job; not bitmap decoding, conversion output, or full window shutdown."
                : "Native video browser retirement; not codec, playback, or outer-tab fault qualification.";
            if (_audioReset)
            {
                actualPresentation = typeof(AudioConverterTab).FullName;
                scope = "Actual configured audio-tab empty-folder scan, held real lease, synchronous nonthrowing native reset reentry, controlled failed roots, independent real fresh lifetime injection and explicit retry/temp retention; not decoding, conversion, or ordinary fresh-source admission while old cleanup fails.";
            }
            if (_imageExpansion)
            {
                actualPresentation = typeof(TextureTab).FullName;
                scope = "Actual standard-image expansion subcoverage through TextureTab and existing decoders; "
                    + "snapshot-failure injection remains OPEN, so full ten-item acceptance is not established.";
            }
            var receiptJson = JsonSerializer.Serialize(new
            {
                schema = 1,
                status = receiptStatus,
                actualPresentation,
                applicationAssembly = PresentationType.Assembly.Location,
                applicationAssemblySha256 = HashFile(PresentationType.Assembly.Location),
                sharedAssemblySha256 = HashFile(typeof(ThumbnailLoader<SfdFileEntry>).Assembly.Location),
                fixtureBytes = 4,
                observations = _observations,
                failure = failure?.ToString(),
                scope
            }, ReceiptOptions);
            if (_imageExpansion)
            {
                var document = JsonNode.Parse(receiptJson)?.AsObject()
                    ?? throw new InvalidOperationException("The standard-image coverage receipt could not be created.");
                document["coverage"] = JsonSerializer.SerializeToNode(GetTextureExpansionCoverage(), ReceiptOptions);
                document["subcoveragePassed"] = imageSubcoveragePassed;
                document["coverageStatus"] = "COVERAGE_INCOMPLETE";
                document["snapshotCleanupFailureCovered"] = false;
                document["fullTenItemAcceptance"] = false;
                document["overallAccepted"] = false;
                receiptJson = document.ToJsonString(ReceiptOptions);
            }
            await File.WriteAllTextAsync(_receipt, receiptJson, CancellationToken.None);
            _state.Text = Succeeded ? "Video browser retirement passed." : "Video browser retirement failed.";
            if (_audioReset)
            {
                _state.Text = Succeeded ? "Audio source retirement passed." : "Audio source retirement failed.";
            }
            if (_imageExpansion)
            {
                _state.Text = imageSubcoveragePassed
                    ? "Expansion subcoverage passed; snapshot-failure injection remains open."
                    : "Standard-image expansion subcoverage failed.";
            }
            Close();
        }
    }

    /// <summary>Runs real source-transfer behavior and two narrowly injected owner-failure paths.</summary>
    /// <returns>Completion after all actual presentation tasks and observations settle.</returns>
    private async Task RunAsync()
    {
        Directory.CreateDirectory(_fixtureDirectory);
        var input = Path.Combine(_fixtureDirectory, "held.vid");
        await File.WriteAllBytesAsync(input, new byte[] { 0x56, 0x49, 0x44, 0x31 }, CancellationToken.None);
        var expectedHash = HashFile(input);
        if (_imageExpansion)
        {
            await CheckTextureSourceExpansionAsync(input);
            if (HashFile(input) != expectedHash)
            {
                throw new InvalidOperationException("The standard-image probe changed its original four-byte fixture.");
            }
            return;
        }
        if (_audioReset)
        {
            await CheckAudioSourceRetirementAsync();
        }
        else if (_bitmapReset)
        {
            await CheckBitmapSourceRetirementAsync(input);
        }
        else
        {
            await CheckHeldSourceAsync(input);
            await CheckClearRetryAsync();
            await CheckDisposalRetryAsync();
            await CheckReentrantClearAsync(input);
        }
        Check("fixture-unchanged", HashFile(input) == expectedHash);
    }

    /// <summary>Uses the presentation's own source-acquiring path, then holds its actual decoder during overlapping teardown.</summary>
    /// <param name="input">The four-byte synthetic source; no media codec is invoked.</param>
    /// <returns>Completion after worker cancellation, lease release, and stale-publication rejection.</returns>
    private async Task CheckHeldSourceAsync(string input)
    {
        var fixture = MountPresentation();
        var source = new FolderAssetSource(_fixtureDirectory);
        var reference = new AssetReference(source.Id, Path.GetFileName(input));
        _browser = new BrowserSession();
        await _browser.ReplaceAsync(source);
        var snapshot = _browser.Current ?? throw new InvalidOperationException("The synthetic source was not published.");
        var entry = new SfdFileEntry
        {
            FileName = Path.GetFileName(input), FilePath = input, RelativePath = Path.GetFileName(input),
            Source = new FileSystemAssetSource(input)
        };
        Invoke(fixture.Presentation, "ConfigureThumbnailCache",
            new ApplicationThumbnailCache("VideoRetirementProbe", Path.Combine(_fixtureDirectory, "cache")));
        await ReplaceAsync(fixture.Presentation, [entry], snapshot);
        var loader = GetField<ThumbnailLoader<SfdFileEntry>>(fixture.Presentation, "_loader");
        var tile = ((IEnumerable)GetField<object>(fixture.Presentation, "_tiles"))
            .Cast<ThumbnailItem<SfdFileEntry>>().Single();
        Check("actual-row-retains-original-entry", ReferenceEquals(tile.Reference, entry) && tile.CanRequestThumbnail);
        Check("lease-transferred-to-actual-loader", GetNullableField(fixture.Presentation, "_lease") is null &&
            GetNullableField(loader, "_inputOwner") is BrowserLease lease && ReferenceEquals(lease.Snapshot, snapshot));

        var failedDecoderOwner = new ProbeOwner(failOnce: true);
        SetField(loader, "_decoderOwner", failedDecoderOwner);
        _heldDecoder = new HeldDecoder(source, reference);
        loader.BeginSession(_heldDecoder.Decode, snapshot.CancellationToken);
        tile.IsRealized = true;
        loader.Request(tile);
        await _heldDecoder.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        await _browser.DisposeAsync();
        Check("root-retired-before-worker-drain", snapshot.CancellationToken.IsCancellationRequested);
        Check("source-readable-after-root-release", await CanOpenAsync(source, reference));

        var clear = ClearAsync(fixture.Presentation);
        var overlappingClear = ClearAsync(fixture.Presentation);
        var disposal = ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask();
        var overlappingDisposal = ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask();
        Check("active-clear-shared", ReferenceEquals(clear, overlappingClear) && !clear.IsCompleted);
        Check("active-shutdown-shared", ReferenceEquals(disposal, overlappingDisposal) && !disposal.IsCompleted);
        Check("source-readable-during-overlapping-drain", await CanOpenAsync(source, reference));

        _heldDecoder.Release();
        await ExpectFailureAsync(clear, failedDecoderOwner.Failure);
        await ExpectFailureAsync(disposal, failedDecoderOwner.Failure);
        Check("worker-read-after-cancellation-before-release", _heldDecoder.ReadAfterCancellation && _heldDecoder.ExitCount == 1);
        Check("actual-source-retained-after-dependent-release-failure", await CanOpenAsync(source, reference) &&
            failedDecoderOwner.Attempts == 1 && failedDecoderOwner.Successes == 0);
        var retry = ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask();
        await retry.WaitAsync(TimeSpan.FromSeconds(10));
        Check("source-released-after-worker-drain", !await CanOpenAsync(source, reference));
        Check("actual-source-owner-retry-succeeded-once", failedDecoderOwner.Attempts == 2 && failedDecoderOwner.Successes == 1);
        await DrainDispatcherAsync();
        Check("late-canceled-thumbnail-not-published", tile.Thumbnail is null);
        Check("successful-shutdown-reused", ReferenceEquals(retry,
            ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask()));
    }

    /// <summary>Injects one actual native loader whose second dependency fails once, then lets real replacement retry it.</summary>
    /// <returns>Completion after the failed clear is recovered and replacement publishes its empty projection.</returns>
    private async Task CheckClearRetryAsync()
    {
        var fixture = MountPresentation();
        var released = new ProbeOwner();
        var failed = new ProbeOwner(failOnce: true);
        var loader = new ThumbnailLoader<SfdFileEntry>(DispatcherQueue, 96, 1, decoderOwner: released, inputOwner: failed);
        SetField(fixture.Presentation, "_loader", loader);
        var firstClear = ClearAsync(fixture.Presentation);
        await ExpectFailureAsync(firstClear, failed.Failure);
        Check("failed-clear-retains-unfinished-owner", failed.Attempts == 1 && failed.Successes == 0 && released.Successes == 1);

        await ReplaceAsync(fixture.Presentation, [], null);
        Check("replacement-retries-failed-clear", failed.Attempts == 2 && failed.Successes == 1);
        Check("clear-retry-does-not-repeat-successful-owner", released.Attempts == 1);
        var recoveredClear = ClearAsync(fixture.Presentation);
        await recoveredClear;
        Check("historical-clear-fault-does-not-poison-replacement", firstClear.IsFaulted && recoveredClear.IsCompletedSuccessfully);
        await ((IAsyncDisposable)fixture.Presentation).DisposeAsync();
        Check("clear-owners-released-once", failed.Successes == 1 && released.Successes == 1);
    }

    /// <summary>Checks retryable disposal through the actual presentation after one dependency rejects its first release.</summary>
    /// <returns>Completion after one-time presentation teardown and successful owner retry.</returns>
    private async Task CheckDisposalRetryAsync()
    {
        var fixture = MountPresentation();
        var released = new ProbeOwner();
        var failed = new ProbeOwner(failOnce: true);
        var loader = new ThumbnailLoader<SfdFileEntry>(DispatcherQueue, 96, 1, decoderOwner: released, inputOwner: failed);
        SetField(fixture.Presentation, "_loader", loader);
        var first = ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask();
        await ExpectFailureAsync(first, failed.Failure);
        Check("failed-shutdown-retains-owner", failed.Attempts == 1 && failed.Successes == 0);
        var retry = ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask();
        await retry;
        Check("shutdown-fault-replaced-by-success", !ReferenceEquals(first, retry) && retry.IsCompletedSuccessfully);
        Check("shutdown-retries-only-unfinished-owner", failed.Attempts == 2 && failed.Successes == 1 && released.Attempts == 1);
        Check("successful-shutdown-stable", ReferenceEquals(retry,
            ((IAsyncDisposable)fixture.Presentation).DisposeAsync().AsTask()));
    }

    /// <summary>Reenters actual clear from a retiring owner and checks that the older replacement never publishes stale rows.</summary>
    /// <param name="input">The same tiny owned input, used only as an unchanged row identity.</param>
    /// <returns>Completion after the callback joins retirement and invalidates the pending replacement.</returns>
    private async Task CheckReentrantClearAsync(string input)
    {
        var fixture = MountPresentation();
        Task? callbackClear = null;
        var owner = new ProbeOwner(onRelease: () => callbackClear = ClearAsync(fixture.Presentation));
        var loader = new ThumbnailLoader<SfdFileEntry>(DispatcherQueue, 96, 1, inputOwner: owner);
        SetField(fixture.Presentation, "_loader", loader);
        var entry = new SfdFileEntry
        {
            FileName = Path.GetFileName(input), FilePath = input, RelativePath = Path.GetFileName(input),
            Source = new FileSystemAssetSource(input)
        };
        await ReplaceAsync(fixture.Presentation, [entry], null);
        Check("owner-callback-reentered-actual-clear", callbackClear is { IsCompletedSuccessfully: true } && owner.Attempts == 1);
        Check("reentrant-clear-prevents-stale-replacement", !((IEnumerable)GetField<object>(fixture.Presentation, "_tiles"))
            .Cast<object>().Any());
        await ((IAsyncDisposable)fixture.Presentation).DisposeAsync();
        Check("reentrant-owner-released-once", owner.Successes == 1);
    }

    /// <summary>Mounts the actual presentation with the production window's ordered, resource-free codec registration.</summary>
    /// <returns>The native controls and their actual internal NMT presentation.</returns>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "The app-owned native probe invokes fixed internal presentation and codec constructors without a shipping test hook.")]
    private PresentationFixture MountPresentation()
    {
        var gallery = new ThumbnailGallery();
        var toolbar = new BrowserFilterToolbar();
        var table = new Grid();
        table.Children.Add(gallery);
        var layout = new Grid { RowSpacing = 8 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(toolbar);
        Grid.SetRow(table, 1);
        layout.Children.Add(table);
        _host.Content = layout;
        var constructor = PresentationType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, [typeof(ThumbnailGallery), typeof(BrowserFilterToolbar), typeof(Grid)], modifiers: null)
            ?? throw new MissingMethodException(PresentationType.FullName, ".ctor");
        var fixture = new PresentationFixture(constructor.Invoke([gallery, toolbar, table]));
        _presentations.Add(fixture);
        Invoke(fixture.Presentation, "ConfigureMediaDecoders", CreateProductionDecoders());
        return fixture;
    }

    /// <summary>Creates the unchanged production provider order for the actual video and audio presentations.</summary>
    /// <returns>The application codec chain; providers are not invoked by the empty audio scan.</returns>
    private static DecodedMediaProviderChain CreateProductionDecoders()
    {
        // Match MainWindow's fallback order; Windows-native admission remains ahead of this chain.
        var providers = new List<IMediaDecoderProvider> { new FfmpegDecoderProvider() };
        (string Name, object?[] Arguments)[] applicationProviders =
        [
            ("Video.StrMediaDecoderProvider", []),
            ("Vid1.Vid1MediaDecoderProvider", [null]),
            ("Audio.XaMediaDecoderProvider", []),
            ("Audio.PssMediaDecoderProvider", [null]),
            ("Audio.PsmfMediaDecoderProvider", [null]),
            ("Audio.VagMediaDecoderProvider", [])
        ];
        foreach (var provider in applicationProviders)
        {
            var providerType = PresentationType.Assembly.GetType(
                "NeversoftMultitool.Core.Formats." + provider.Name, throwOnError: true)!;
            providers.Add((IMediaDecoderProvider)(Activator.CreateInstance(providerType,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null, args: provider.Arguments, culture: null)
                ?? throw new InvalidOperationException("The production codec provider was not constructed.")));
        }
        return new DecodedMediaProviderChain(providers);
    }

    /// <summary>Invokes one real presentation method, preserving its exact synchronous failure rather than reflection wrapping.</summary>
    /// <param name="presentation">The actual internal application instance.</param>
    /// <param name="method">The stable internal lifecycle method name.</param>
    /// <param name="arguments">The method's existing arguments.</param>
    /// <returns>The method's actual return value.</returns>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "Only fixed production lifecycle methods are invoked by this app-owned probe; no external member discovery is accepted.")]
    private static object? Invoke(object presentation, string method, params object?[] arguments)
    {
        var member = presentation.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(presentation.GetType().FullName, method);
        try
        {
            return member.Invoke(presentation, arguments);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
    }

    /// <summary>Runs actual source replacement without reproducing its projection or retirement logic.</summary>
    /// <param name="presentation">The real internal presentation.</param>
    /// <param name="entries">The exact original operation entries.</param>
    /// <param name="snapshot">The real source snapshot, or null for an empty legacy replacement.</param>
    /// <returns>The application's replacement task.</returns>
    private static Task ReplaceAsync(object presentation, IEnumerable<SfdFileEntry> entries, BrowserSnapshot? snapshot) =>
        (Task)(Invoke(presentation, "ReplaceItemsAsync", entries, snapshot)
            ?? throw new InvalidOperationException("Replacement did not return its task."));

    /// <summary>Returns the actual source-clear attempt, allowing identity and overlapping ownership to be observed.</summary>
    /// <param name="presentation">The real internal presentation.</param>
    /// <returns>The application's retained clear task.</returns>
    private static Task ClearAsync(object presentation) =>
        (Task)(Invoke(presentation, "ClearAsync") ?? throw new InvalidOperationException("Clear did not return its task."));

    /// <summary>Reads a private field only for controlled fault injection and direct ownership observations.</summary>
    /// <param name="owner">The real presentation or shared loader.</param>
    /// <param name="name">The field's existing name.</param>
    /// <returns>The exact retained object, including null.</returns>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "Fixed private fields are observed only to qualify actual presentation ownership in this app-owned native probe.")]
    private static object? GetNullableField(object owner, string name) =>
        (owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.GetType().FullName, name)).GetValue(owner);

    /// <summary>Reads a required retained field and rejects a missing or differently typed implementation explicitly.</summary>
    /// <typeparam name="T">The actual retained object's type.</typeparam>
    /// <param name="owner">The real presentation.</param>
    /// <param name="name">The field's existing name.</param>
    /// <returns>The exact retained object.</returns>
    private static T GetField<T>(object owner, string name) where T : class =>
        GetNullableField(owner, name) as T ?? throw new InvalidOperationException("Required retained field is absent: " + name);

    /// <summary>Injects an actual native loader with narrowly controlled owner failure and no substitute retirement reducer.</summary>
    /// <param name="owner">The application's real presentation instance.</param>
    /// <param name="name">The existing loader field.</param>
    /// <param name="value">The real shared loader whose owner rejects one release.</param>
    [SuppressMessage("Major Code Smell", "S3011",
        Justification = "Controlled loader/owner injection is restricted to this native behavioral probe and creates no application test seam.")]
    private static void SetField(object owner, string name, object value) =>
        (owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.GetType().FullName, name)).SetValue(owner, value);

    /// <summary>Requires the injected failure to propagate through actual cleanup, including an aggregate preserving its identity.</summary>
    /// <param name="attempt">The application's failing cleanup attempt.</param>
    /// <param name="expected">The exact once-only injected owner error.</param>
    /// <returns>Completion only when the expected error was retained.</returns>
    private static async Task ExpectFailureAsync(Task attempt, Exception expected)
    {
        try
        {
            await attempt.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception actual) when (ReferenceEquals(actual, expected) ||
            actual is AggregateException aggregate && aggregate.Flatten().InnerExceptions.Contains(expected))
        {
            return;
        }
        throw new InvalidOperationException("The actual presentation did not propagate the injected owner failure.");
    }

    /// <summary>Checks source liveness using an actual borrowed source read rather than private disposed flags.</summary>
    /// <param name="source">The presentation's original folder source.</param>
    /// <param name="reference">The exact synthetic member reference.</param>
    /// <returns>True until source disposal rejects new reads.</returns>
    private static async Task<bool> CanOpenAsync(FolderAssetSource source, AssetReference reference)
    {
        try
        {
            await using var stream = await source.OpenReadAsync(reference);
            return stream.ReadByte() == 0x56;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Lets queued normal-priority thumbnail results pass through the actual native dispatcher before assertions.</summary>
    /// <returns>Completion of one low-priority native marker.</returns>
    private Task DrainDispatcherAsync()
    {
        var marker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => marker.TrySetResult()))
        {
            marker.TrySetException(new InvalidOperationException("The native dispatcher rejected its drain marker."));
        }
        return marker.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Records a concrete observation and immediately rejects unsuccessful acceptance.</summary>
    /// <param name="name">The invariant behavioral assertion identifier.</param>
    /// <param name="passed">Whether the actual observation met the expected lifecycle rule.</param>
    private void Check(string name, bool passed)
    {
        _observations.Add(new Observation(name, passed));
        if (!passed)
        {
            throw new InvalidOperationException("Native video browser observation failed: " + name);
        }
    }

    /// <summary>Releases held work and every actual presentation before deleting only the probe's four-byte fixture.</summary>
    /// <returns>Completion after resource release and bounded owned-output cleanup.</returns>
    public ValueTask DisposeAsync() => new(CleanupAsync());

    /// <summary>Drains actual owned resources and removes only the exact synthetic fixture, without recursive deletion.</summary>
    /// <returns>Completion after cleanup, or a visible error if an owner or unexpected file prevents release.</returns>
    private async Task CleanupAsync()
    {
        _heldDecoder?.Release();
        if (_imageExpansion)
        {
            ReleaseTextureExpansionReads();
            await CleanupTextureExpansionAsync();
        }
        if (_audioReset)
        {
            await CleanupAudioAsync();
        }
        await CleanupBitmapAsync();
        foreach (var fixture in _presentations)
        {
            await ((IAsyncDisposable)fixture.Presentation).DisposeAsync();
        }
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }
        var input = Path.Combine(_fixtureDirectory, "held.vid");
        if (File.Exists(input))
        {
            File.Delete(input);
        }
        if (Directory.Exists(_fixtureDirectory))
        {
            // The uninitialized cache has no disposable handle. Default List mode requests no original
            // posters before the controlled factory replaces that session. Unexpected cache files remain
            // a visible failure: this removal is deliberately nonrecursive.
            Directory.Delete(_fixtureDirectory);
        }
    }

    /// <summary>Marks manual or premature window closure as a failed probe and frees the controlled worker wait.</summary>
    /// <param name="sender">This owned window.</param>
    /// <param name="args">The native close notification.</param>
    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        if (_imageExpansion)
        {
            ReleaseTextureExpansionReads();
        }
        _heldDecoder?.Release();
        _bitmapJobRelease.TrySetResult();
    }

    /// <summary>Hashes one built assembly or four-byte owned fixture without retaining an extra complete file buffer.</summary>
    /// <param name="path">The exact source or built payload path.</param>
    /// <returns>The lowercase SHA-256 identity.</returns>
    private static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    /// <summary>Retains one actual internal presentation for cleanup independently of currently mounted content.</summary>
    /// <param name="Presentation">The real NMT presentation instance.</param>
    private sealed record PresentationFixture(object Presentation);

    /// <summary>One invariant observation written to the bounded JSON receipt.</summary>
    /// <param name="Name">The behavior checked.</param>
    /// <param name="Passed">Whether the actual native observation succeeded.</param>
    private sealed record Observation(string Name, bool Passed);

    /// <summary>Produces one pixel only after controlled release, while reading the real source after cancellation.</summary>
    private sealed class HeldDecoder(FolderAssetSource source, AssetReference reference)
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _readAfterCancellation;
        private int _exitCount;

        /// <summary>Completes when the actual loader worker invokes this factory.</summary>
        internal Task Entered => _entered.Task;
        /// <summary>Whether the worker read the original source after cancellation but before owner release.</summary>
        internal bool ReadAfterCancellation => Volatile.Read(ref _readAfterCancellation) == 1;
        /// <summary>The number of completed decoder calls.</summary>
        internal int ExitCount => Volatile.Read(ref _exitCount);

        /// <summary>Holds a dedicated thumbnail worker for at most fifteen seconds, then returns owned late pixels.</summary>
        /// <param name="entry">The original operation entry retained by the actual tile.</param>
        /// <param name="pixels">The actual loader's maximum extent; the synthetic result is one pixel.</param>
        /// <param name="token">The actual source/session cancellation token.</param>
        /// <returns>One owned red RGBA pixel, which a canceled session must not publish.</returns>
        internal DecodedImage Decode(SfdFileEntry entry, int pixels, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
            if (!source.PathComparer.Equals(entry.RelativePath, reference.Path))
            {
                throw new InvalidDataException("The actual loader supplied a different source occurrence.");
            }
            _entered.TrySetResult();
            // Hold through cancellation to qualify source lifetime; the independent deadline still bounds the worker.
            if (!_release.Task.Wait(TimeSpan.FromSeconds(15), CancellationToken.None))
            {
                throw new TimeoutException("The controlled video thumbnail worker was not released.");
            }
            // This synchronous factory runs on the loader's dedicated worker, never on the XAML thread.
            // Its intentionally noncancelable post-cancellation read verifies that the source is still owned.
            using var input = source.OpenReadAsync(reference, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (token.IsCancellationRequested && input.ReadByte() == 0x56)
            {
                Interlocked.Exchange(ref _readAfterCancellation, 1);
            }
            Interlocked.Increment(ref _exitCount);
            return new DecodedImage(1, 1, new byte[] { 255, 0, 0, 255 });
        }

        /// <summary>Unblocks the controlled worker during normal retirement, failure, or manual closure.</summary>
        internal void Release() => _release.TrySetResult();
    }

    /// <summary>Provides an independently controlled once-only cleanup failure to an actual native thumbnail loader.</summary>
    private sealed class ProbeOwner(bool failOnce = false, Action? onRelease = null) : IAsyncDisposable
    {
        private int _attempts;
        private int _successes;
        /// <summary>The exact expected failure object, preserved through actual owner cleanup.</summary>
        internal IOException Failure { get; } = new("Controlled video thumbnail owner release failure.");
        /// <summary>The number of actual loader release attempts.</summary>
        internal int Attempts => Volatile.Read(ref _attempts);
        /// <summary>The number of successful releases; repeated successes are observable failures.</summary>
        internal int Successes => Volatile.Read(ref _successes);

        /// <summary>Fails the first release when configured, then records successful retries without hiding duplicate releases.</summary>
        /// <returns>The exact injected first failure or an immediately completed successful release.</returns>
        public ValueTask DisposeAsync()
        {
            var attempt = Interlocked.Increment(ref _attempts);
            if (failOnce && attempt == 1)
            {
                return ValueTask.FromException(Failure);
            }
            onRelease?.Invoke();
            Interlocked.Increment(ref _successes);
            return ValueTask.CompletedTask;
        }
    }
}
