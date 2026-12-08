// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Settings;

namespace NeversoftMultitool;

/// <summary>
///     The Files view's saved choices in the workflow settings file, under the browser id "Files": the view mode
///     (read and written by Shared's toolbar) and Include subfolders ("Browser.Files.Recursive"). Writes are made in
///     the order chosen; a failure is reported, never thrown. The asset layout keeps its pane widths and collapsed
///     panes in the same file (<see cref="OpenStore" />).
/// </summary>
/// <remarks>Use on the UI thread; the file work runs on workers.</remarks>
internal sealed class FilesViewSettings
{
    private Task _write = Task.CompletedTask;

    /// <summary>Points at the application's workflow settings file without touching disk.</summary>
    internal FilesViewSettings()
    {
        Browser = new BrowserViewSettings(OpenStore(), "Files");
    }

    /// <summary>
    ///     A store over the application's workflow settings file, without touching disk; each store keeps the other
    ///     writers' settings when it writes one.
    /// </summary>
    /// <returns>A new store.</returns>
    internal static WorkflowSettingsStore OpenStore() => new(Path.Combine(
        Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json"));

    /// <summary>The Shared settings the toolbar reads and writes the view mode through.</summary>
    internal BrowserViewSettings Browser { get; }

    /// <summary>Raised on the UI thread when reading or writing a choice fails.</summary>
    internal event EventHandler<Exception>? Failed;

    /// <summary>Reads Include subfolders; on when nothing is saved or reading fails.</summary>
    /// <returns>The saved choice.</returns>
    internal async Task<bool> LoadIncludeSubfoldersAsync()
    {
        try
        {
            return await Browser.LoadIncludeSubfoldersAsync();
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
            return true;
        }
    }

    /// <summary>Saves Include subfolders after any earlier write.</summary>
    /// <param name="include">The person's choice.</param>
    internal void SaveIncludeSubfolders(bool include) => _write = SaveAfterAsync(_write, include);

    /// <summary>The last write, which never faults; awaited before the view retires.</summary>
    /// <returns>Completion of every write so far.</returns>
    internal Task FlushAsync() => _write;

    /// <summary>Writes one choice after the previous write.</summary>
    /// <param name="previous">The previous write, which never faults.</param>
    /// <param name="include">The choice to save.</param>
    /// <returns>Completion of this write.</returns>
    private async Task SaveAfterAsync(Task previous, bool include)
    {
        await previous;
        try
        {
            await Browser.SaveIncludeSubfoldersAsync(include);
        }
        catch (Exception error)
        {
            Failed?.Invoke(this, error);
        }
    }
}
