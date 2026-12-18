#if WINDOWS_GUI
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using NeversoftMultitool.CLI;
using WinRT;
using UnhandledExceptionEventArgs = System.UnhandledExceptionEventArgs;

namespace NeversoftMultitool;

public static class GuiEntryPoint
{
    private const int AttachParentProcess = -1;

    public static int Run(string[] args)
    {
        // A bare folder or archive path becomes the Explore source at startup.
        App.Picture = PagePicture.Parse(args);
        string? picture = App.Picture?.Path;
        App.StartupSource = Array.Find(args, a => (Directory.Exists(a) || File.Exists(a)) &&
            !string.Equals(Path.GetFullPath(a), picture, StringComparison.OrdinalIgnoreCase));
        return Start();
    }

    /// <summary>Starts the application with the viewer-timing window in place of the main window.</summary>
    /// <param name="startup">The parsed request, read once when the application launches.</param>
    /// <returns>Zero after the application exits, or one when it failed to start.</returns>
    /// <remarks>
    ///     The window closes itself at the plan's deadline. If the UI thread cannot, a watchdog ends the process with
    ///     exit code 3 after a grace period; rows already written stay on disk. The caller's synchronization context
    ///     is restored afterwards, because the application's own context cannot run anything once its queue has ended.
    /// </remarks>
    internal static int RunViewerTiming(ViewerTimingStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        App.ViewerTiming = startup;
        var callerContext = SynchronizationContext.Current;
        using var watchdog = new Timer(static _ => EndAfterDeadline(), null,
            startup.Plan.Deadline + ViewerTimingPlan.WatchdogGrace, Timeout.InfiniteTimeSpan);
        try
        {
            return Start();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(callerContext);
        }
    }

    /// <summary>Ends a viewer-timing process whose window missed its own deadline.</summary>
    private static void EndAfterDeadline()
    {
        Console.Error.WriteLine("[viewer-timing] The window did not close by its deadline; ending the process.");
        Environment.Exit(3);
    }

    /// <summary>Starts the WinUI application on the calling STA thread and returns when it exits.</summary>
    private static int Start()
    {
        AttachConsole(AttachParentProcess);

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            Console.WriteLine("[NeversoftMultitool] Starting GUI mode...");
            ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                _ = p;
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });

            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FATAL] Application crashed: {ex.GetType().Name}");
            Console.WriteLine($"[FATAL] Message: {ex.Message}");
            Console.WriteLine($"[FATAL] Stack trace:\n{ex.StackTrace}");
            if (ex.InnerException != null)
            {
                Console.WriteLine($"[FATAL] Inner exception: {ex.InnerException.GetType().Name}");
                Console.WriteLine($"[FATAL] Inner message: {ex.InnerException.Message}");
            }

            return 1;
        }
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        Console.WriteLine($"[FATAL] Unhandled domain exception: {ex?.GetType().Name ?? "Unknown"}");
        Console.WriteLine($"[FATAL] Message: {ex?.Message ?? "No message"}");
        Console.WriteLine($"[FATAL] IsTerminating: {e.IsTerminating}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Console.WriteLine($"[ERROR] Unobserved task exception: {e.Exception.GetType().Name}");
        Console.WriteLine($"[ERROR] Message: {e.Exception.Message}");
        e.SetObserved();
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);
}
#endif
