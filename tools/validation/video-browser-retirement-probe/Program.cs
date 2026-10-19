using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Starts the app-owned native lifecycle probe without changing the application's normal entry point.</summary>
internal static class Program
{
    /// <summary>Runs one native probe and returns a failure code unless its assertions and cleanup both finish.</summary>
    /// <param name="args">One new JSON receipt path, optionally followed by --bitmap-reset for the real bitmap-tab checks.</param>
    /// <returns>Zero only after all behavioral checks and ordinary window closure succeed.</returns>
    [STAThread]
    private static int Main(string[] args)
    {
        var bitmapReset = args.Length == 2 && args[1] == "--bitmap-reset";
        if (args.Length != 1 && !bitmapReset)
        {
            Console.Error.WriteLine("Expected one new JSON receipt path and optional --bitmap-reset.");
            return 2;
        }

        var receipt = Path.GetFullPath(args[0]);
        if (!Directory.Exists(Path.GetDirectoryName(receipt)) || File.Exists(receipt) ||
            Directory.Exists(receipt) || Directory.Exists(receipt + ".fixture"))
        {
            Console.Error.WriteLine("The receipt and its fixture must be new within an existing evidence directory.");
            return 2;
        }

        VideoBrowserRetirementProbe? window = null;
        try
        {
            ComWrappersSupport.InitializeComWrappers();
            Application.Start(parameters =>
            {
                _ = parameters;
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread()));
                _ = new ProbeApplication(receipt, created => window = created, bitmapReset);
            });
            return window?.Succeeded == true ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

}
