// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>One row of the Extraction results: a checked file's tree path, and "Extracted" or why it failed.</summary>
/// <param name="Path">The file's tree path.</param>
/// <param name="Detail">"Extracted", or the reason the file was not written.</param>
internal sealed record FilesExtractionRow(string Path, string Detail)
{
    /// <summary>The row's accessible name, its two columns as BMT's ExtractionRow reads them.</summary>
    /// <returns>The path and the detail, joined by ", ".</returns>
    public override string ToString() => Path + ", " + Detail;
}

/// <summary>
///     BMT's Extraction results (AssetBrowserTab.Export.cs, ExtractionProgressTable): while an Extract runs, one row
///     per file as it ends, its tree path beside "Extracted" or the reason it failed, so a failure says why on the page
///     and is not only counted. The rows come from the Extract's results (<see cref="FilesExtractionResults" />), at
///     most 160 every 150 ms as BMT drains its queue, and the rest, 160 at a time with a yield between, when the
///     Extract ends. The table shows from its first row; the next Extract, or another source, clears it.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesExtractionResultsTable : IDisposable
{
    private const int RowsPerTick = 160;
    private readonly ListView _table;
    private readonly DispatcherQueueTimer _timer;
    private bool _disposed;
    private LocalizationController? _localization;
    private FilesExtractionResults? _results;

    /// <summary>Connects the page's table; nothing shows until an Extract reports a file.</summary>
    /// <param name="table">The page's Extraction results.</param>
    internal FilesExtractionResultsTable(ListView table)
    {
        _table = table;
        _timer = table.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(150);
        _timer.Tick += OnTick;
    }

    /// <summary>Uses the window's language for "Extracted" and the catalog reasons, once.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization) => _localization ??= localization;

    /// <summary>Clears the table for a new Extract and starts taking its rows.</summary>
    /// <returns>The results the Extract's parts report to.</returns>
    internal FilesExtractionResults Begin()
    {
        Reset();
        var results = new FilesExtractionResults();
        if (!_disposed)
        {
            _results = results;
            _timer.Start();
        }

        return results;
    }

    /// <summary>
    ///     The Extract ended: no more rows are taken, and the rest show 160 at a time with a yield between batches, as
    ///     BMT drains its queue.
    /// </summary>
    /// <returns>Completion after the last row is shown, or after another Extract or source took the table.</returns>
    internal async Task EndAsync()
    {
        _timer.Stop();
        if (_results is not { } results)
        {
            return;
        }

        // Without the window's language no row can show, so nothing is waited for.
        while (!_disposed && _localization is not null && ReferenceEquals(_results, results) && results.HasLines)
        {
            Drain(results, RowsPerTick);
            if (results.HasLines)
            {
                await Task.Delay(1);
            }
        }

        if (ReferenceEquals(_results, results))
        {
            _results = null;
        }
    }

    /// <summary>
    ///     Another source is shown, or a new Extract starts: the rows go, and an Extract running unseen adds none.
    /// </summary>
    internal void Reset()
    {
        _timer.Stop();
        _results = null;
        if (!_disposed)
        {
            _table.Items.Clear();
            _table.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Stops taking rows.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _results = null;
    }

    /// <summary>Takes the rows reported since the last tick.</summary>
    /// <param name="sender">The timer.</param>
    /// <param name="args">Unused.</param>
    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_results is { } results)
        {
            Drain(results, RowsPerTick);
        }
    }

    /// <summary>
    ///     Adds up to a number of reported rows, oldest first, and shows the table once it has one. A failure to show
    ///     them is traced: the Extract and its summary go on.
    /// </summary>
    /// <param name="results">The Extract's results the rows come from.</param>
    /// <param name="most">The most rows to add now.</param>
    private void Drain(FilesExtractionResults results, int most)
    {
        if (_disposed || _localization is not { } localization)
        {
            return;
        }

        try
        {
            var catalog = localization.Language;
            var written = catalog.GetString("Files.Extract.Written");
            for (var added = 0; added < most && results.TryTake(out var line); added++)
            {
                _table.Items.Add(new FilesExtractionRow(line.Path, line.Failure?.Resolve(catalog) ?? written));
            }

            if (_table.Items.Count > 0)
            {
                _table.Visibility = Visibility.Visible;
            }
        }
        catch (Exception error)
        {
            Trace.TraceError("The Extraction results could not show a file: {0}", error);
        }
    }
}
