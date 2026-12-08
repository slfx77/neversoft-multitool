// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Layout;

namespace NeversoftMultitool;

/// <summary>
///     The player surface of the Files preview, for video files (<see cref="FilesVideoFiles.IsVideoFile" />), as the
///     Video view previewed them: its preview pipeline (<see cref="VideoConverterTabPreviewController" />) plays the
///     file through Windows, the game codecs or an FFmpeg conversion, Zoom to fit or 100% sizes the picture
///     (<see cref="FilesVideoZoom" />), and the volume is kept between sessions. <see cref="FilesVideoPreview" />
///     decides what is played: the Video view's gates, the file's lease and its metadata probe.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
public sealed partial class FilesVideoSurface : UserControl, IFilesPreviewSurface, IAsyncDisposable
{
    private readonly DebouncedAction _persistVolume;
    private readonly VideoConverterTabPreviewController _preview;
    private readonly IDisposable _roundedClip;
    private readonly FilesVideoZoom _sizing;
    private readonly FilesVideoPreview _video;
    private bool _clipDisposed;
    private bool _decoders;
    private Task? _disposal;
    private bool _disposed;
    private bool _playerDisposed;

    /// <summary>Creates the surface; Configure and ConfigureMediaDecoders connect it before the first video.</summary>
    public FilesVideoSurface()
    {
        InitializeComponent();
        Player.Volume = UserSettings.PlayerVolume;
        _persistVolume = new DebouncedAction(DispatcherQueue, TimeSpan.FromMilliseconds(400),
            () => UserSettings.PlayerVolume = Player.Volume);
        _preview = new VideoConverterTabPreviewController(new VideoPreviewView
        {
            PreviewLoading = LoadingRing,
            VideoPlaceholderPanel = Placeholder,
            PreviewFileNameText = FileNameText,
            PreviewInfoText = InfoText,
            PreviewErrorText = ErrorText,
            VideoPlayer = Player,
            TempDir = Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "VideoPreview")
        });
        _video = new FilesVideoPreview(_preview, InfoText, ErrorText);
        _sizing = new FilesVideoZoom(Zoom, Scroller, PanHost, Player, () => _preview.NaturalVideoSize);
        // 100% needs the opened stream's natural size, so it is applied again whenever a stream opens.
        _preview.MediaOpened = _sizing.Apply;
        _roundedClip = RoundedClipHelper.Apply(Player, 8);
        Player.VolumeChanged += OnVolumeChanged;
    }

    /// <inheritdoc />
    FilesPreviewSurface IFilesPreviewSurface.Kind => FilesPreviewSurface.Media;

    /// <inheritdoc />
    UIElement IFilesPreviewSurface.Element => this;

    /// <summary>Connects the Files preview's way back for a file the gates refuse.</summary>
    /// <param name="decline">Shows a refused file on its next surface (FilesPreviewHost.Reroute).</param>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    /// <exception cref="InvalidOperationException">The surface is already connected.</exception>
    internal void Configure(Action<BrowseNode> decline) => _video.Configure(decline);

    /// <summary>Plays with the window's codecs, as the Video view did: Windows, then FFmpeg and game codecs.</summary>
    /// <param name="decoders">The window's codec chain.</param>
    /// <exception cref="ArgumentNullException">The chain is null.</exception>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders)
    {
        _preview.ConfigureMediaDecoders(decoders);
        _decoders = true;
    }

    /// <inheritdoc />
    bool IFilesPreviewSurface.CanShow(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return !_disposed && _decoders && _video.CanShow(node, tree);
    }

    /// <inheritdoc />
    Task IFilesPreviewSurface.ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return _disposed ? Task.CompletedTask : _video.ShowAsync(node, tree, token);
    }

    /// <inheritdoc />
    async ValueTask IFilesPreviewSurface.ClearAsync()
    {
        if (_disposed)
        {
            return;
        }

        _sizing.EndPan();
        await _preview.ClearPreviewAsync();
    }

    /// <summary>Retires the zoom, the probes, the pipeline, then the player; a failed attempt can be retried.</summary>
    /// <returns>The current attempt.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is null || _disposal.IsFaulted || _disposal.IsCanceled)
        {
            _disposal = DisposeCoreAsync();
        }

        return new ValueTask(_disposal);
    }

    /// <summary>Keeps the volume the person set, 400 ms after the last change.</summary>
    /// <param name="sender">The player.</param>
    /// <param name="volume">Unused; the player's volume is read when it is saved.</param>
    private void OnVolumeChanged(object? sender, double volume) => _persistVolume.Invoke();

    /// <summary>Retires the zoom, the probes, the pipeline, the clip and the player; failures go together.</summary>
    /// <returns>Completion after every owner was visited.</returns>
    private async Task DisposeCoreAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            Player.VolumeChanged -= OnVolumeChanged;
        }

        List<Exception> failures = [];
        try
        {
            _sizing.Dispose();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            // A probe may still hand a failed read guard to the pipeline, so it ends first.
            await _video.DisposeAsync();
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        var preview = _preview.DisposeAsync().AsTask();
        try
        {
            await preview;
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            if (!_clipDisposed)
            {
                _roundedClip.Dispose();
                _clipDisposed = true;
            }

            // A pipeline that did not retire may still drive the player, which therefore stays.
            if (preview.IsCompletedSuccessfully && !_playerDisposed)
            {
                Player.Dispose();
                _playerDisposed = true;
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files video surface could not be retired.", failures);
        }
    }
}
