// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     What the Files player surface (<see cref="FilesVideoSurface" />) shows of a video file, as the Video view
///     previewed it, through that view's preview pipeline (<see cref="VideoConverterTabPreviewController" />). The
///     first time a file is shown its bytes pass the Video view's gates
///     (<see cref="FilesVideoFiles.IsAdmittedAsync" />): a file they refuse, which the Video view never listed, goes
///     back to the Files preview and shows its Contents. A loose file's duration and resolution are probed once,
///     after its playback started, as the Video view's background pass probed them.
/// </summary>
/// <remarks>
///     Use on the UI thread. A shown file's lease is taken here and handed to the pipeline, which releases it after the
///     playback retired; a read whose cleanup failed is retired before its lease, on that pipeline's retry. The probe
///     runs beside the next selections, which do not wait for it (a STR probe reads every sector header and takes no
///     token); it holds only the opened source's lease, which may outlive the shown file, and
///     <see cref="DisposeAsync" /> waits for it, so it ends before the surface retires the pipeline.
/// </remarks>
internal sealed class FilesVideoPreview : IAsyncDisposable
{
    private readonly TextBlock _error;
    private readonly bool _ffmpegAvailable;
    private readonly TextBlock _info;
    private readonly VideoConverterTabPreviewController _preview;
    private readonly ConditionalWeakTable<BrowseNode, VideoState> _states = new();
    private Action<BrowseNode>? _decline;
    private bool _disposed;
    private Task _probes = Task.CompletedTask;

    /// <summary>Works with the surface's preview pipeline and its text lines.</summary>
    /// <param name="preview">The surface's pipeline, which the surface retires after this.</param>
    /// <param name="info">The line under the name, which the probe's values fill.</param>
    /// <param name="error">The error line; while it shows, the probe leaves the info line alone.</param>
    internal FilesVideoPreview(VideoConverterTabPreviewController preview, TextBlock info, TextBlock error)
    {
        _preview = preview;
        _info = info;
        _error = error;
        // The Video view looked for ffmpeg once, when it was made; the pipeline's conversion fallback needs it.
        _ffmpegAvailable = SfdConverter.FindFfmpeg() is not null;
    }

    /// <summary>Connects the Files preview's way back for a file the gates refuse.</summary>
    /// <param name="decline">Shows a refused file on its next surface (FilesPreviewHost.Reroute).</param>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    /// <exception cref="InvalidOperationException">The preview is already connected.</exception>
    internal void Configure(Action<BrowseNode> decline)
    {
        ArgumentNullException.ThrowIfNull(decline);
        if (_decline is not null)
        {
            throw new InvalidOperationException("The Files video preview is already connected.");
        }

        _decline = decline;
    }

    /// <summary>Whether a node is a video file the gates admitted or have not read yet.</summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <returns>False for another node, a file the gates refused, and while the source is closing.</returns>
    internal bool CanShow(BrowseNode node, BrowseTree tree)
    {
        if (_disposed || _decline is null || !FilesVideoFiles.IsVideoFile(node))
        {
            return false;
        }

        try
        {
            // Not known yet, or admitted: a file the gates refused is shown on its next surface.
            return StateOf(node, tree) is { Admitted: not false };
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing; Contents or the next selection takes over.
            return false;
        }
    }

    /// <summary>
    ///     Shows a video file. The first time, the shown video stops and the gates read the file; an admitted file's
    ///     lease then goes to the pipeline, which plays it, and a loose file's probe starts, which this does not await.
    /// </summary>
    /// <param name="node">The selected node, which <see cref="CanShow" /> accepted.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <param name="token">The selection's token.</param>
    /// <returns>Completion after the playback was prepared, or the file went back to the Files preview.</returns>
    internal async Task ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested || StateOf(node, tree) is not { } state)
        {
            return;
        }

        if (state.Admitted is null)
        {
            // The Video view's preview stopped the shown video at once; here it stops before the gates read.
            await _preview.ClearPreviewAsync();
            if (!_disposed && !token.IsCancellationRequested)
            {
                await AdmitAsync(node, tree, state, token);
            }
        }

        if (_disposed || token.IsCancellationRequested || state.Admitted != true ||
            AcquireLease(node, tree) is not { } lease)
        {
            return;
        }

        // The pipeline takes the lease and stops the previous video first, as the Video view's preview did.
        await _preview.ShowPreviewAsync(state.Entry, _ffmpegAvailable, lease, ReferenceOf(node, tree), token);
        // Not awaited: the Video view probed in the background, and the next selection must not wait for a scan.
        _probes = Task.WhenAll(_probes, ProbeAsync(node, tree, state, token));
    }

    /// <summary>Stops starting probes and waits for the running ones; a failure is thrown once.</summary>
    /// <returns>Completion after every probe ended.</returns>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        var probes = _probes;
        _probes = Task.CompletedTask;
        // A probe whose read guard failed hands that guard to the pipeline, so probes end before the pipeline does.
        await probes;
    }

    /// <summary>The lease that keeps a node's bytes readable, or null when its source is closing.</summary>
    /// <param name="node">The node to read.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The lease, or null.</returns>
    private static MediaInputLease? AcquireLease(BrowseNode node, BrowseTree tree)
    {
        try
        {
            return BrowseAssetSources.AcquireLease(node, tree);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            // The source is closing or was replaced; nothing of it is read any more.
            return null;
        }
    }

    /// <summary>The exact occurrence of a node, which keys the preview's codec state, or null.</summary>
    /// <param name="node">The node shown.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The reference, or null when the scope gives none or is closing.</returns>
    private static AssetReference? ReferenceOf(BrowseNode node, BrowseTree tree)
    {
        try
        {
            return BrowseAssetSources.ReferenceOf(node, tree);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>A localized "Unknown" for a value the probe did not find, as the Video view showed it.</summary>
    /// <param name="value">The probed or stored value.</param>
    /// <returns>The value, or the Unknown marker.</returns>
    private static object Known(string value) =>
        string.IsNullOrWhiteSpace(value) ? new ResourceArgument("VideoBrowser.ValueUnknown") : value;

    /// <summary>The Video view's row for a video node: its bytes, names and metadata, made once per node.</summary>
    /// <param name="node">A video file node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The state, or null when the node's bytes cannot be borrowed.</returns>
    private VideoState? StateOf(BrowseNode node, BrowseTree tree)
    {
        if (_states.TryGetValue(node, out var known))
        {
            return known;
        }

        if (BrowseAssetSources.Create(node, tree) is not { } source)
        {
            return null;
        }

        var entry = new SfdFileEntry
        {
            FileName = node.Name,
            FilePath = source.DisplayName,
            Source = source,
            RelativePath = node.Path,
            SizeDisplay = node.Size is { } size ? FilesVideoMetadata.FormatFileSize(size) : string.Empty
        };
        return _states.GetValue(node, _ => new VideoState(entry));
    }

    /// <summary>
    ///     Reads a file's first bytes through the Video view's gates, once, under the file's lease, and keeps the
    ///     answer; a refused file goes back to the Files preview.
    /// </summary>
    /// <param name="node">The node shown.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <param name="state">Its state, which keeps the answer.</param>
    /// <param name="token">The selection's token.</param>
    /// <returns>Completion after the answer was kept, or nothing was read.</returns>
    private async Task AdmitAsync(BrowseNode node, BrowseTree tree, VideoState state, CancellationToken token)
    {
        if (AcquireLease(node, tree) is not { } lease)
        {
            return;
        }

        IAsyncDisposable? release = lease;
        try
        {
            state.Admitted = await Task.Run(() => FilesVideoFiles.IsAdmittedAsync(state.Entry.Source, token).AsTask(),
                token);
        }
        catch (Exception error) when (ArchiveVideoAdmission.GetRetirement(error) is { } owner)
        {
            // The entry's read cursor did not close: it retires before the lease, on the pipeline's retry path.
            _preview.RetainSourceRetirement(new MediaInputOwner(owner, lease));
            release = null;
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (release is not null)
            {
                await release.DisposeAsync();
            }
        }

        if (state.Admitted == false)
        {
            Trace.TraceInformation("Not a video the Video view listed: {0}", node.Path);
            _decline?.Invoke(node);
        }
    }

    /// <summary>
    ///     Probes a loose file's duration and resolution once, as the Video view's background pass did (archive entries
    ///     stay unknown, as they did there), and shows them under the playing file unless it shows an error.
    /// </summary>
    /// <param name="node">The node shown.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <param name="state">Its state, which keeps the values.</param>
    /// <param name="token">The selection's token; once canceled, the values are kept but not shown.</param>
    /// <returns>Completion after the probe and its lease release.</returns>
    private async Task ProbeAsync(BrowseNode node, BrowseTree tree, VideoState state, CancellationToken token)
    {
        if (_disposed || state.Probed || token.IsCancellationRequested ||
            state.Entry.Source is not FileSystemAssetSource { FileSystemPath: { } path } ||
            AcquireLease(node, tree) is not { } lease)
        {
            return;
        }

        state.Probed = true;
        IAsyncDisposable? release = lease;
        try
        {
            var (duration, resolution) = await Task.Run(() => FilesVideoMetadata.ProbeFileAsync(path, token), token);
            var entry = state.Entry;
            entry.DurationDisplay = entry.DurationDisplay.Length == 0 ? duration : entry.DurationDisplay;
            entry.ResolutionDisplay = entry.ResolutionDisplay.Length == 0 ? resolution : entry.ResolutionDisplay;
            if (!_disposed && !token.IsCancellationRequested && _error.Visibility != Visibility.Visible)
            {
                LiveText.Bind(_info, TextBlock.TextProperty, "VideoPreview.Metadata",
                    Known(entry.ResolutionDisplay), Known(entry.DurationDisplay), Known(entry.SizeDisplay));
            }
        }
        catch (Exception error)
        {
            if (FilesVideoMetadata.GetProbeRetirement(error) is { } owner)
            {
                // A native probe or its read guard did not close: they retire before the lease.
                _preview.RetainSourceRetirement(new MediaInputOwner(owner, lease));
                release = null;
            }

            if (error is OperationCanceledException && token.IsCancellationRequested)
            {
                state.Probed = false;
            }
            else
            {
                Trace.TraceError("Video metadata probe failed for {0}: {1}", path, error);
            }
        }
        finally
        {
            if (release is not null)
            {
                await release.DisposeAsync();
            }
        }
    }

    /// <summary>What the preview keeps for one video node, as the Video view kept its row.</summary>
    /// <param name="entry">The row the pipeline reads.</param>
    private sealed class VideoState(SfdFileEntry entry)
    {
        /// <summary>The row the pipeline reads: the file's bytes, names, size and metadata.</summary>
        internal SfdFileEntry Entry { get; } = entry;

        /// <summary>Whether the gates admitted the file; null until they read it.</summary>
        internal bool? Admitted { get; set; }

        /// <summary>Whether its metadata probe ran or runs.</summary>
        internal bool Probed { get; set; }
    }
}
