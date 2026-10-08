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
        try
        {
            Console.WriteLine("[NeversoftMultitool] Creating main window...");
            MainWindow = new MainWindow();
            Console.WriteLine("[NeversoftMultitool] Activating main window...");
            MainWindow.Activate();
            Console.WriteLine("[NeversoftMultitool] Main window activated");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CRASH] OnLaunched failed: {ex}");
            throw;
        }
    }
}
