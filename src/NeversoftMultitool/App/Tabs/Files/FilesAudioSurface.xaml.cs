// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>
///     The player surface of the Files preview for sounds (<see cref="FilesAudioFiles.IsAudio" />), as the Audio view
///     previewed them: Windows plays a sound first, then the window's codec chain, with the waveform under the player,
///     and the volume is kept between sessions. <see cref="FilesAudioPreview" /> decides what is played and
///     <see cref="FilesAudioPlayback" /> makes the player's input.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
public sealed partial class FilesAudioSurface : UserControl, IFilesPreviewSurface, IAsyncDisposable
{
    private readonly NativeMediaSession _media;
    private readonly DebouncedAction _persistVolume;
    private readonly FilesAudioPlayback _playback = new();
    private FilesAudioPreview? _preview;
    private Task? _disposal;
    private bool _disposed;
    private bool _mediaDisposed;
    private bool _playerDisposed;

    /// <summary>Creates the surface; Configure and ConfigureMediaDecoders connect it before the first sound.</summary>
    public FilesAudioSurface()
    {
        InitializeComponent();
        Player.Volume = UserSettings.PlayerVolume;
        _persistVolume = new DebouncedAction(DispatcherQueue, TimeSpan.FromMilliseconds(400),
            () => UserSettings.PlayerVolume = Player.Volume);
        _media = new NativeMediaSession(Player);
        _media.Failed += OnFailed;
        Player.VolumeChanged += OnVolumeChanged;
    }

    /// <inheritdoc />
    FilesPreviewSurface IFilesPreviewSurface.Kind => FilesPreviewSurface.Audio;

    /// <inheritdoc />
    UIElement IFilesPreviewSurface.Element => this;

    /// <summary>Raised when the person changes the selected VAB preview rate.</summary>
    internal event SelectionChangedEventHandler VabRateChanged
    {
        add => VabRate.SampleRateChanged += value;
        remove => VabRate.SampleRateChanged -= value;
    }

    /// <summary>The preview, made once the rows are known.</summary>
    private FilesAudioPreview Preview =>
        _preview ?? throw new InvalidOperationException("The Files audio surface is not connected.");

    /// <summary>Connects the rows Files keeps per audio file and the Files preview's way back for a refused file.</summary>
    /// <param name="rows">The audio rows, shared with the bank listing and Extract.</param>
    /// <param name="decline">Shows a refused file on its next surface (FilesPreviewHost.Reroute).</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The surface is already connected.</exception>
    internal void Configure(FilesAudioRows rows, Action<BrowseNode> decline)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(decline);
        if (_preview is not null)
        {
            throw new InvalidOperationException("The Files audio surface is already connected.");
        }

        _preview = new FilesAudioPreview(rows, _media, Player, _playback,
            new FilesAudioView(Icon, Placeholder, LoadingRing, FileNameText, InfoText, ErrorText, BankMember, VabRate, MidiOptions));
        _preview.Configure(decline);
    }

    /// <summary>Hosts the window's MIDI settings beside the selected MIDI's preview.</summary>
    internal void ConfigureMidiOptions(FrameworkElement options) => MidiOptions.Content = options;

    /// <summary>Plays with the window's codecs after Windows, as the Audio view did.</summary>
    /// <param name="decoders">The window's codec chain.</param>
    /// <exception cref="ArgumentNullException">The chain is null.</exception>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders) =>
        _playback.ConfigureMediaDecoders(decoders);

    /// <inheritdoc />
    bool IFilesPreviewSurface.CanShow(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return !_disposed && _preview is { } preview && preview.CanShow(node);
    }

    /// <inheritdoc />
    Task IFilesPreviewSurface.ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return _disposed ? Task.CompletedTask : Preview.ShowAsync(node, tree, token);
    }

    /// <inheritdoc />
    async ValueTask IFilesPreviewSurface.ClearAsync()
    {
        if (_disposed || _preview is null)
        {
            return;
        }

        await _preview.ClearAsync();
        await _playback.RetireAsync(deleteFolder: false);
    }

    /// <summary>Stops the sound, retires the session, the inputs and the player; a failed attempt can be retried.</summary>
    /// <returns>The current attempt.</returns>
    public ValueTask DisposeAsync()
    {
        if (_disposal is null || _disposal.IsFaulted || _disposal.IsCanceled)
        {
            _disposal = DisposeCoreAsync();
        }

        return new ValueTask(_disposal);
    }

    /// <summary>Shows the player's failure under the sound.</summary>
    /// <param name="sender">The session.</param>
    /// <param name="message">The decoder's or Windows' message.</param>
    private void OnFailed(object? sender, string message) => _preview?.ShowFailure(message);

    /// <summary>Keeps the volume the person set, 400 ms after the last change.</summary>
    /// <param name="sender">The player.</param>
    /// <param name="volume">Unused; the player's volume is read when it is saved.</param>
    private void OnVolumeChanged(object? sender, double volume) => _persistVolume.Invoke();

    /// <summary>Retires the session, then the inputs and their folder, then the player; failures go together.</summary>
    /// <returns>Completion after every owner was visited.</returns>
    private async Task DisposeCoreAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _preview?.Dispose();
            Player.VolumeChanged -= OnVolumeChanged;
            _media.Failed -= OnFailed;
        }

        List<Exception> failures = [];
        if (!_mediaDisposed)
        {
            try
            {
                await _media.DisposeAsync();
                _mediaDisposed = true;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        try
        {
            if (_preview is { } preview)
            {
                await preview.RetryMemberInputsAsync();
            }
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        try
        {
            await _playback.RetireAsync(deleteFolder: true);
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        // A session that did not retire may still drive the player, which therefore stays.
        if (_mediaDisposed && !_playerDisposed)
        {
            try
            {
                Player.Dispose();
                _playerDisposed = true;
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files audio surface could not be retired.", failures);
        }
    }
}
