using Microsoft.UI.Xaml;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Loads compiled native XAML metadata and actual shared resources for the app-owned lifecycle probe.</summary>
public sealed partial class ProbeApplication : Application
{
    private readonly string? _receipt;
    private readonly bool _bitmapReset;
    private readonly bool _audioReset;
    private readonly bool _imageExpansion;
    private readonly Action<VideoBrowserRetirementProbe>? _publishWindow;

    /// <summary>Initializes the compiled application resources and metadata used by shared native controls.</summary>
    /// <remarks>The parameterless constructor is available to generated XAML metadata; launch requires explicit probe context.</remarks>
    public ProbeApplication()
    {
        UnhandledException += OnUnhandledException;
        InitializeComponent();
    }

    /// <summary>Retains native launch diagnostics without handling or accepting the original failure.</summary>
    /// <param name="sender">The native application reporting its unhandled failure.</param>
    /// <param name="args">The original exception and XAML diagnostic; Handled remains unchanged.</param>
    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        Console.Error.WriteLine($"Native probe unhandled XAML/WinRT failure (0x{args.Exception.HResult:X8}): {args.Message}");
        Console.Error.WriteLine(args.Exception);
    }

    /// <summary>Initializes actual compiled resources and retains the explicit evidence destination and window callback.</summary>
    /// <param name="receipt">The already validated new JSON receipt path.</param>
    /// <param name="publishWindow">Retains the actual window for the process's final result.</param>
    /// <param name="bitmapReset">Runs the real bitmap-tab source-retirement checks instead of the unchanged video cohort.</param>
    /// <param name="audioReset">Runs only the optional actual audio-tab source-retirement checks.</param>
    /// <param name="imageExpansion">Runs actual standard-image expansion subcoverage with open snapshot coverage.</param>
    internal ProbeApplication(string receipt, Action<VideoBrowserRetirementProbe> publishWindow,
        bool bitmapReset = false, bool audioReset = false, bool imageExpansion = false) : this()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receipt);
        ArgumentNullException.ThrowIfNull(publishWindow);
        _receipt = receipt;
        _publishWindow = publishWindow;
        _bitmapReset = bitmapReset;
        _audioReset = audioReset;
        _imageExpansion = imageExpansion;
    }

    /// <summary>Creates and activates actual native controls after application resources and the dispatcher are ready.</summary>
    /// <param name="args">The native launch notification; file and protocol activation are not handled.</param>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (_receipt is null || _publishWindow is null)
        {
            throw new InvalidOperationException("The native probe requires its explicit evidence and window context.");
        }
        if (_bitmapReset || _audioReset || _imageExpansion)
        {
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("ms-appx:///App/Styles/TabStyles.xaml")
            });
        }
        var window = new VideoBrowserRetirementProbe(_receipt, _bitmapReset, _audioReset, _imageExpansion);
        _publishWindow(window);
        window.Activate();
    }
}
