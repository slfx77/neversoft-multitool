using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using UnhandledExceptionEventArgs = Microsoft.UI.Xaml.UnhandledExceptionEventArgs;

namespace NeversoftMultitool;

public partial class App : Application
{
    private const int AttachParentProcess = -1;

    public App()
    {
        AttachConsole(AttachParentProcess);
        Console.WriteLine("[NeversoftMultitool] Application starting...");

        UnhandledException += App_UnhandledException;

        try
        {
            InitializeComponent();
            Console.WriteLine("[NeversoftMultitool] App initialized");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CRASH] App.InitializeComponent failed: {ex}");
            throw;
        }
    }

    /// <summary>Folder or archive given on the command line, opened as the Explore source at startup.</summary>
    /// <remarks>Lets the application be pointed at a game folder or archive without driving the modal picker,
    /// which is what makes its Explore crossing measurable. Mirrors AweMultitool and OregonTrailViewer.</remarks>
    public static string? StartupSource { get; set; }

    /// <summary>The viewer-timing request set by its command before the application starts, or null for the main window.</summary>
    /// <remarks>Set in code from the parsed verb only; when present, launch opens the self-closing timing window.</remarks>
    internal static ViewerTimingStartup? ViewerTiming { get; set; }

    /// <summary>A developer request to draw one page into a file outside the desktop, or null for an ordinary start.</summary>
    internal static PagePicture? Picture { get; set; }

    public new static App Current => (App)Application.Current;

    public Window? MainWindow { get; private set; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    private static void App_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Console.WriteLine($"[CRASH] Unhandled exception: {e.Exception}");
        Console.WriteLine($"[CRASH] Message: {e.Message}");
        e.Handled = false;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (ViewerTiming is { } timing)
        {
            // The timing window replaces the main window; it closes itself and exits the application.
            try
            {
                MainWindow = new ViewerTimingWindow(timing);
                MainWindow.Activate();
            }
            catch (Exception ex)
            {
                // No dialog and no lingering window: record the cause for the command and end the application.
                timing.Fail(ex);
                Exit();
            }

            return;
        }

        try
        {
            Console.WriteLine("[NeversoftMultitool] Creating main window...");
            MainWindow = new MainWindow();
            Console.WriteLine("[NeversoftMultitool] Activating main window...");
            if (Picture is null) MainWindow.Activate();
            else Slfx77.Multitool.WinUI.Shell.WindowPicture.ShowOutsideDesktop(MainWindow);
            Console.WriteLine("[NeversoftMultitool] Main window activated");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CRASH] OnLaunched failed: {ex}");
            throw;
        }
    }
}
