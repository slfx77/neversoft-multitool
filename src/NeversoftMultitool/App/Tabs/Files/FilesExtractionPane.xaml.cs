// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Extraction settings rail page of Explore &gt; Assets: the Textures section
///     (<see cref="TexturesExtractionSection" />), the output folder, Extract and Cancel, and the export's progress. The
///     output folder follows the opened source's folder, as the Textures view's did, until the person types or picks
///     one. Extract exports the texture files of the selection (<see cref="FilesTextureFiles" />) through
///     <see cref="FilesTextureExtraction" />.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
public sealed partial class FilesExtractionPane : UserControl, IAsyncDisposable
{
    private readonly FilesTextureExtraction _job;
    private readonly TexturesExtractionSection _textures;
    private bool _disposed;
    private bool _hasSource;
    private CancellationTokenSource? _listing;
    private bool _outputChosen;
    private ScopedWindowWorkflowServices? _paneStatus;
    private FilesTextureRows? _rows;
    private bool _settingDefaultOutput;
    private Func<(BrowseTree Tree, BrowseNode Node)?>? _target;

    /// <summary>Creates the page; <see cref="Configure" /> and <see cref="ConfigureStatus" /> connect it.</summary>
    public FilesExtractionPane()
    {
        InitializeComponent();
        _textures = new TexturesExtractionSection(CreateSubdirectories, IncludeDds, IncludeMipAtlas);
        _job = new FilesTextureExtraction(ExtractionProgress, ExtractionStatus, UpdateCommands);
        OutputFolder.PathChanged += OnOutputPathChanged;
        OutputFolder.BrowseRequested += OnOutputBrowseRequested;
        ExtractButton.Click += OnExtractClick;
        CancelButton.Click += OnCancelClick;
    }

    /// <summary>Connects the texture rows and the selection Extract exports.</summary>
    /// <param name="rows">The texture rows shared with the preview and the tile pictures.</param>
    /// <param name="target">The tree and the node the preview shows, or the level the gallery lists; null without a tree.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Configure(FilesTextureRows rows, Func<(BrowseTree Tree, BrowseNode Node)?> target)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(target);
        _rows = rows;
        _target = target;
    }

    /// <summary>
    ///     Keeps the pane's first status, which outlives every source, for the export; the first call also connects
    ///     the output folder and the progress text to the window's language.
    /// </summary>
    /// <param name="status">The pane's status service.</param>
    internal void ConfigureStatus(ScopedWindowWorkflowServices status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (_disposed || _paneStatus is not null)
        {
            return;
        }

        _paneStatus = status;
        OutputFolder.Initialize(status.Localization, "Files.Extraction.Output");
        _job.Initialize(status.Localization);
    }

    /// <summary>A source is listed: Extract is offered, and the output folder follows the source's folder unless chosen.</summary>
    /// <param name="folder">The opened folder, or the folder holding the opened archive; null or empty keeps the output.</param>
    internal void ShowSource(string? folder)
    {
        if (_disposed)
        {
            return;
        }

        _hasSource = true;
        if (!_outputChosen && !string.IsNullOrEmpty(folder))
        {
            _settingDefaultOutput = true;
            try
            {
                OutputFolder.Path = folder;
            }
            finally
            {
                _settingDefaultOutput = false;
            }
        }

        UpdateCommands();
    }

    /// <summary>
    ///     The source is being replaced: an archive listing before an export stops and Extract waits for the next
    ///     source; a running export continues unseen.
    /// </summary>
    /// <returns>Completion after the progress is cleared and failed texture inputs were retried.</returns>
    internal Task ResetAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _hasSource = false;
        StopListing();
        UpdateCommands();
        return _job.ResetAsync();
    }

    /// <summary>Stops following the controls and stops an archive listing, then cancels and drains a running export.</summary>
    /// <returns>Completion after the export retired.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        OutputFolder.PathChanged -= OnOutputPathChanged;
        OutputFolder.BrowseRequested -= OnOutputBrowseRequested;
        ExtractButton.Click -= OnExtractClick;
        CancelButton.Click -= OnCancelClick;
        StopListing();
        await _job.DisposeAsync();
    }

    /// <summary>Stops the archive listing before an export, if one runs; that Extract ends without exporting.</summary>
    private void StopListing() => _listing?.Cancel();

    /// <summary>
    ///     Offers Extract with a source and an output folder while no export runs and no archive listing before one, and
    ///     Cancel while either runs.
    /// </summary>
    private void UpdateCommands()
    {
        var busy = _job.IsBusy || _listing is not null;
        ExtractButton.IsEnabled = !_disposed && _hasSource && !busy && !string.IsNullOrWhiteSpace(OutputFolder.Path);
        CancelButton.IsEnabled = !_disposed && busy;
    }

    /// <summary>A typed output folder is the person's choice from now on.</summary>
    /// <param name="sender">The output folder control.</param>
    /// <param name="args">Unused.</param>
    private void OnOutputPathChanged(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        if (!_settingDefaultOutput)
        {
            _outputChosen = true;
        }

        UpdateCommands();
    }

    /// <summary>Picks an output folder; picking the folder already shown is a choice too.</summary>
    /// <param name="sender">The output folder control.</param>
    /// <param name="args">Unused.</param>
    private async void OnOutputBrowseRequested(object sender, RoutedEventArgs args)
    {
        if (_disposed || _paneStatus is not { } status)
        {
            return;
        }

        try
        {
            var path = await OutputFolder.PickAsync(() => status.PickFolderAsync(), () => !_disposed);
            if (path is null || _disposed)
            {
                return;
            }

            _outputChosen = true;
            UpdateCommands();
        }
        catch (Exception error)
        {
            if (!_disposed)
            {
                status.SetStatus(error.Message);
            }
        }
    }

    /// <summary>
    ///     Exports the texture files of the selection: the selected file, a selected member's container, or every
    ///     texture file under the selected folder or archive, or under the listed level when nothing is selected. The
    ///     archives the Textures view's scan reads, those nested in an opened one and the DS carts in the opened folder,
    ///     are listed first. A refused Extract says why on the page as well as in the window status.
    /// </summary>
    /// <param name="sender">Extract.</param>
    /// <param name="args">Unused.</param>
    private async void OnExtractClick(object sender, RoutedEventArgs args)
    {
        if (_disposed || _job.IsBusy || _listing is not null || _paneStatus is not { } status || _rows is not { } rows ||
            _target?.Invoke() is not { } target || !OutputFolder.TryCapturePath(out var output) || output is null)
        {
            return;
        }

        try
        {
            if (!await ListArchivesAsync(target.Tree, target.Node) || _disposed || _job.IsBusy ||
                _target?.Invoke() is not { } now || !ReferenceEquals(now.Tree, target.Tree))
            {
                return;
            }

            var files = FilesTextureFiles.Under(target.Node);
            if (FilesTextureExport.Plan(rows, target.Tree, files, output, _textures.Capture()) is not { } export)
            {
                Report(status, "Files.Extract.NoTextures", target.Node.Name);
                return;
            }

            await _job.RunAsync(export, status);
        }
        catch (Exception error)
        {
            Trace.TraceError("Texture extraction failed: {0}", error);
            Report(status, "Status.TextureExtractionFailed", error.Message);
        }
    }

    /// <summary>
    ///     Lists the archives an Extract reads before its export is planned, with "Opening x..." on the page and Cancel
    ///     offered meanwhile, as the Textures view's scan showed its archive entries being read.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="node">The selection.</param>
    /// <returns>False when Cancel, another source or the page's disposal stopped the listing.</returns>
    private async Task<bool> ListArchivesAsync(BrowseTree tree, BrowseNode node)
    {
        using var listing = new CancellationTokenSource();
        _listing = listing;
        UpdateCommands();
        // Made on the UI thread, so reports arrive there; a report after the listing ended or was stopped is dropped.
        var opening = new Progress<string>(name =>
        {
            if (ReferenceEquals(_listing, listing) && !listing.IsCancellationRequested)
            {
                _job.ShowMessage("Files.Status.Opening", name);
            }
        });
        try
        {
            await FilesTextureFiles.ListTextureArchivesAsync(tree, node, opening, listing.Token);
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            // Cancel says so itself; another source or the page's disposal ends the Extract without a message.
            return false;
        }
        finally
        {
            _listing = null;
            UpdateCommands();
        }
    }

    /// <summary>Writes a message to the window status and shows it on the page.</summary>
    /// <param name="status">The pane's status service.</param>
    /// <param name="key">The catalog key.</param>
    /// <param name="arguments">The message's values.</param>
    private void Report(ScopedWindowWorkflowServices status, string key, params object?[] arguments)
    {
        status.SetStatusResource(key, arguments);
        _job.ShowMessage(key, arguments);
    }

    /// <summary>Stops the archive listing before an export, or asks the running export to stop.</summary>
    /// <param name="sender">Cancel.</param>
    /// <param name="args">Unused.</param>
    private void OnCancelClick(object sender, RoutedEventArgs args)
    {
        if (_listing is null)
        {
            _job.Cancel();
            return;
        }

        StopListing();
        if (_paneStatus is { } status)
        {
            Report(status, "Status.TextureExtractionCancelled");
        }
    }
}
