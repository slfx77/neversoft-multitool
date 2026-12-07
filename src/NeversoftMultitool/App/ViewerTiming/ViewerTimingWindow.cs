// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.WinUI.Direct3D12;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;
using Windows.Graphics;

namespace NeversoftMultitool;

/// <summary>A code-only window that hosts the Models tab's native view, runs the timing phases and closes itself.</summary>
/// <remarks>
///     It owns its localization, graphics and presenter as the main window does, and retires them in the same order:
///     the presenter and its view first, then the original files, then the graphics. It shows no dialog and waits for
///     no input. The run ends at the plan's deadline, on the first failure, or when the window is asked to close; the
///     window then closes once the view has retired, and exits the application. A stop that arrives before the
///     preview has loaded starts the run anyway, already stopped, so it writes its failure row and retires. Only a
///     retirement that never completes is left to the entry point's watchdog.
/// </remarks>
internal sealed class ViewerTimingWindow : Window, IAsyncDisposable
{
    private readonly Direct3D12Graphics _graphics;
    private readonly LocalizationController _localization;
    private readonly NativeScenePreview _preview = new();
    private readonly NativeScenePresenter _presenter;
    private readonly ViewerTimingStartup _startup;
    private readonly CancellationTokenSource _stop;
    private bool _retired;
    private bool _retiring;
    private ViewerTimingRun? _run;
    private bool _started;

    /// <summary>Builds the window, its native preview and presenter, sized to the plan's client area.</summary>
    /// <param name="startup">The plan to run and where the run reports back.</param>
    /// <exception cref="ArgumentNullException">The startup request is null.</exception>
    internal ViewerTimingWindow(ViewerTimingStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        _startup = startup;
        _stop = new CancellationTokenSource(startup.Plan.Deadline);
        var language = new DisplayLanguage(ExploreStrings.Create);
        Title = language.GetString("CLI.Console.ViewerTiming.WindowTitle");
        _localization = new LocalizationController(language);
        var root = new Grid();
        root.Children.Add(_preview);
        Content = root;
        Slfx77.Multitool.WinUI.Localization.Localization.SetContext(root, _localization);
        var services = new WindowWorkflowServices(this, _localization, static _ => { }, static (_, _) => { },
            (_, failure) => Stop(failure));
        _graphics = new Direct3D12Graphics();
        _presenter = new NativeScenePresenter(_preview, _graphics, services);
        AppWindow.ResizeClient(new SizeInt32(startup.Plan.Width, startup.Plan.Height));
        AppWindow.Closing += OnClosing;
        _preview.Loaded += OnPreviewLoaded;
        // The deadline fires on a timer thread; the window answers it on its own thread.
        var queue = DispatcherQueue;
        DispatcherQueueHandler stopped = OnStopped;
        _stop.Token.Register(() => queue.TryEnqueue(stopped));
    }

    /// <summary>Starts the run when the native preview first joins the visual tree.</summary>
    private void OnPreviewLoaded(object sender, RoutedEventArgs args)
    {
        Start();
    }

    /// <summary>Starts a run that the deadline or a stop overtook before the preview loaded.</summary>
    /// <remarks>
    ///     The run finds its token cancelled, writes the first file's failure row and returns, and the window retires
    ///     as after any run. A stop that names its own cause recorded it first; only the deadline arrives without one.
    /// </remarks>
    private void OnStopped()
    {
        if (_started)
        {
            return;
        }

        _startup.Fail(new TimeoutException(string.Format(CultureInfo.InvariantCulture,
            "The native preview did not load before the run's deadline of {0:0} s.",
            _startup.Plan.Deadline.TotalSeconds)));
        Start();
    }

    /// <summary>Starts the run once.</summary>
    private void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _ = RunAsync();
    }

    /// <summary>Keeps the window open until its view has retired; a close request only stops the run.</summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_retired)
        {
            return;
        }

        args.Cancel = true;
        Stop(new OperationCanceledException("The timing window was asked to close before the run finished."));
    }

    /// <summary>Records the failure that stops the run and ends the run's current phase.</summary>
    private void Stop(Exception failure)
    {
        _startup.Fail(failure);
        if (!_retired)
        {
            _stop.Cancel();
        }
    }

    /// <summary>Runs every phase, then retires the window whatever happened.</summary>
    private async Task RunAsync()
    {
        var run = new ViewerTimingRun(_startup, _presenter, _preview.View);
        _run = run;
        try
        {
            await run.RunAsync(_stop.Token);
        }
        catch (Exception failure)
        {
            _startup.Fail(failure);
        }

        await RetireAsync();
    }

    /// <summary>Retires the view, then the original files of the run, then the graphics.</summary>
    /// <returns>Completion after retirement; a failure is recorded on the startup request, not thrown.</returns>
    /// <remarks>
    ///     Only the first call retires. A view that fails to retire keeps the files, graphics and localization it may
    ///     still use; the process exit releases them.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_retiring)
        {
            return;
        }

        _retiring = true;
        var viewRetired = false;
        try
        {
            await _presenter.DisposeAsync();
            viewRetired = true;
            if (_run is { } run)
            {
                await run.RetireInputsAsync();
            }

            _graphics.Dispose();
        }
        catch (Exception failure)
        {
            _startup.Fail(failure);
        }
        finally
        {
            _retired = true;
            _stop.Dispose();
            if (viewRetired)
            {
                _localization.Dispose();
            }
        }
    }

    /// <summary>Retires what the window owns, then closes it and exits the application.</summary>
    private async Task RetireAsync()
    {
        try
        {
            await DisposeAsync();
        }
        finally
        {
            try
            {
                Close();
            }
            finally
            {
                Application.Current.Exit();
            }
        }
    }
}
