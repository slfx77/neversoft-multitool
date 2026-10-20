using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace NeversoftMultitool.Validation.VideoBrowserRetirement;

/// <summary>Starts the app-owned native lifecycle probe without changing the application's normal entry point.</summary>
internal static class Program
{
    /// <summary>Runs one native probe and returns a failure code unless its assertions and cleanup both finish.</summary>
    /// <param name="args">One new JSON receipt path, optionally followed by --bitmap-reset, --audio-reset or --image-expansion.</param>
    /// <returns>Zero only after all behavioral checks and ordinary window closure succeed.</returns>
    [STAThread]
    private static int Main(string[] args)
    {
        var bitmapReset = args.Length == 2 && args[1] == "--bitmap-reset";
        var audioReset = args.Length == 2 && args[1] == "--audio-reset";
        var imageExpansion = args.Length == 2 && args[1] == "--image-expansion";
        if (args.Length != 1 && !bitmapReset && !audioReset && !imageExpansion)
        {
            Console.Error.WriteLine("Expected one new JSON receipt path and one optional mode: --bitmap-reset, --audio-reset or --image-expansion.");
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
                _ = new ProbeApplication(receipt, created => window = created, bitmapReset, audioReset, imageExpansion);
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
