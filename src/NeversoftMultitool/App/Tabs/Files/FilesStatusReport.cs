// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The window status of the Files pane: the messages the Files view writes there and the failures its
///     collaborators report, each under its catalogue key. A settings failure goes to the first status the pane had,
///     every other message to the newest, which belongs to the source shown.
/// </summary>
/// <remarks>Use on the UI thread. The handlers are made once, so they can be removed from the events they joined.</remarks>
internal sealed class FilesStatusReport
{
    private ScopedWindowWorkflowServices? _first;
    private bool _stopped;

    /// <summary>Makes the handlers; nothing is written until the window configures a status.</summary>
    internal FilesStatusReport()
    {
        OrderFailed = (_, error) => Report("Files.Status.OrderFailed", error.Message);
        ThumbnailsFailed = (_, error) => Report("Files.Status.ThumbnailsFailed", error.Message);
        PreviewFailed = (_, error) => Report("Files.Status.PreviewFailed", error.Message);
        SettingsFailed = OnSettingsFailed;
    }

    /// <summary>The pane's newest status, or null before the window configured one.</summary>
    internal ScopedWindowWorkflowServices? Current { get; private set; }

    /// <summary>Reports that search, the type filter or the sort could not be applied.</summary>
    internal EventHandler<Exception> OrderFailed { get; }

    /// <summary>Reports that tile pictures could not be drawn.</summary>
    internal EventHandler<Exception> ThumbnailsFailed { get; }

    /// <summary>Reports a preview failure.</summary>
    internal EventHandler<Exception> PreviewFailed { get; }

    /// <summary>Reports that the saved view settings could not be read or written.</summary>
    internal EventHandler<Exception> SettingsFailed { get; }

    /// <summary>Keeps the window's status for this pane: the first for settings, the newest for the source.</summary>
    /// <param name="status">The pane's status service.</param>
    internal void Configure(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _first ??= status;
        Current = status;
    }

    /// <summary>Writes a message to the window status for this pane, unless the view was retired.</summary>
    /// <param name="key">The catalog key.</param>
    /// <param name="arguments">The message's values.</param>
    internal void Report(string key, params object?[] arguments)
    {
        if (!_stopped)
        {
            Current?.SetStatusResource(key, arguments);
        }
    }

    /// <summary>Stops writing view messages; settings failures are still reported.</summary>
    internal void Stop() => _stopped = true;

    /// <summary>Reports a settings failure in the window status.</summary>
    /// <param name="sender">The browser.</param>
    /// <param name="error">The failure.</param>
    private void OnSettingsFailed(object? sender, Exception error)
    {
        System.Diagnostics.Trace.TraceError("Files view settings failed: {0}", error);
        (_first ?? Current)?.SetStatusResource("Files.Status.SettingsFailed", error.Message);
    }
}
