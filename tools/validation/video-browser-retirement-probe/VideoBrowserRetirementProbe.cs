using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Images;
using Windows.Graphics;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Exercises actual NMT audio-tab source and conversion retirement with real XAML controls and leases.</summary>
/// <remarks>
/// Reflection only reaches the internal tab and injects controlled owners; retirement logic is never copied.
/// An external process deadline is still required to distinguish a hung native dispatcher from successful acceptance.
/// The video browser cohort left with the Video tab (plan A.5 batch N4b); the window keeps its original name.
/// </remarks>
internal sealed partial class VideoBrowserRetirementProbe : Window, IAsyncDisposable
{
    private static readonly JsonSerializerOptions ReceiptOptions = new() { WriteIndented = true };
    private readonly string _receipt;
    private readonly string _fixtureDirectory;
    private readonly Grid _root = new() { Padding = new Thickness(24), RowSpacing = 12 };
    private readonly TextBlock _state = new() { Text = "Checking audio source retirement." };
    private readonly ContentControl _host = new();
    private readonly List<Observation> _observations = [];
    private BrowserSession? _browser;
    private bool _closing;

    /// <summary>Reserves new bounded evidence and mounts the shared native controls without loading user settings.</summary>
    /// <param name="receipt">A new JSON file in an existing evidence directory.</param>
    internal VideoBrowserRetirementProbe(string receipt)
    {
        _receipt = receipt;
        _fixtureDirectory = receipt + ".fixture";
        using var reservation = File.Open(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(_state);
        Grid.SetRow(_host, 1);
        _root.Children.Add(_host);
        Content = _root;
        Title = "NMT audio source retirement probe";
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
            try
            {
                await DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception cleanupError)
            {
                failure = failure is null ? cleanupError : new AggregateException(failure, cleanupError);
            }
        }
        Succeeded = failure is null && !_closing && _observations.All(observation => observation.Passed);
        var receiptStatus = Succeeded ? "passed" : "failed";
        var actualPresentation = typeof(AudioConverterTab).FullName;
        var applicationAssembly = typeof(AudioConverterTab).Assembly.Location;
        const string scope = "Actual configured audio-tab empty-folder scan, held real lease, synchronous nonthrowing native reset reentry, controlled failed roots, independent real fresh lifetime injection and explicit retry/temp retention; actual conversion-controller/typed-presenter cancellation failure, overlapping/reentrant retirement and retained-source retry; not audio decoding, converted output, or ordinary fresh-source admission while old cleanup fails.";
        var receiptJson = JsonSerializer.Serialize(new
        {
            schema = 1,
            status = receiptStatus,
            actualPresentation,
            applicationAssembly,
            applicationAssemblySha256 = HashFile(applicationAssembly),
            sharedAssemblySha256 = HashFile(typeof(ThumbnailLoader<>).Assembly.Location),
            fixtureBytes = 4,
            observations = _observations,
            failure = failure?.ToString(),
            scope
        }, ReceiptOptions);
        await File.WriteAllTextAsync(_receipt, receiptJson, CancellationToken.None);
        _state.Text = Succeeded ? "Audio source retirement passed." : "Audio source retirement failed.";
        Close();
    }

    /// <summary>Runs the actual audio-tab source and conversion retirement scenarios.</summary>
    /// <returns>Completion after all actual tab tasks and observations settle.</returns>
    private async Task RunAsync()
    {
        Directory.CreateDirectory(_fixtureDirectory);
        var input = Path.Combine(_fixtureDirectory, "held.vid");
        await File.WriteAllBytesAsync(input, new byte[] { 0x56, 0x49, 0x44, 0x31 }, CancellationToken.None);
        var expectedHash = HashFile(input);
        await CheckAudioSourceRetirementAsync();
        Check("fixture-unchanged", HashFile(input) == expectedHash);
    }

    /// <summary>Creates the unchanged production provider order for the actual audio tab.</summary>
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
            var providerType = typeof(AudioConverterTab).Assembly.GetType(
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
            throw new InvalidOperationException("Native retirement observation failed: " + name);
        }
    }

    /// <summary>Releases the actual tab and its sources before deleting only the probe's four-byte fixture.</summary>
    /// <returns>Completion after resource release and bounded owned-output cleanup.</returns>
    public ValueTask DisposeAsync() => new(CleanupAsync());

    /// <summary>Drains actual owned resources and removes only the exact synthetic fixture, without recursive deletion.</summary>
    /// <returns>Completion after cleanup, or a visible error if an owner or unexpected file prevents release.</returns>
    private async Task CleanupAsync()
    {
        await CleanupAudioAsync();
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
            // Unexpected files remain a visible failure: this removal is deliberately nonrecursive.
            Directory.Delete(_fixtureDirectory);
        }
    }

    /// <summary>Marks manual or premature window closure as a failed probe.</summary>
    /// <param name="sender">This owned window.</param>
    /// <param name="args">The native close notification.</param>
    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
    }

    /// <summary>Hashes one built assembly or four-byte owned fixture without retaining an extra complete file buffer.</summary>
    /// <param name="path">The exact source or built payload path.</param>
    /// <returns>The lowercase SHA-256 identity.</returns>
    private static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    /// <summary>One invariant observation written to the bounded JSON receipt.</summary>
    /// <param name="Name">The behavior checked.</param>
    /// <param name="Passed">Whether the actual native observation succeeded.</param>
    private sealed record Observation(string Name, bool Passed);

    /// <summary>Provides an independently controlled once-only cleanup failure to an actual native owner.</summary>
    private sealed class ProbeOwner(bool failOnce = false, Action? onRelease = null) : IAsyncDisposable
    {
        private int _attempts;
        private int _successes;
        /// <summary>The exact expected failure object, preserved through actual owner cleanup.</summary>
        internal IOException Failure { get; } = new("Controlled owner release failure.");
        /// <summary>The number of actual release attempts.</summary>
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
