// SPDX-License-Identifier: 0BSD
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

internal sealed class J2meRiderPosePreview
{
    private readonly FrameworkElement _controls;
    private readonly ComboBox _clip;
    private readonly ComboBox _key;
    private readonly NumberBox _phase;
    private readonly CheckBox _mirror;
    private readonly Button _playPause;
    private readonly TextBlock _unavailable;
    private readonly ImagePreviewControl _preview;
    private readonly Action<Func<Task>, Func<bool>> _observe;
    private readonly Action _updateExport;
    private Selection? _selection;
    private DisplayedPose? _displayed;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _renderCancellation;
    private Playback? _playback;
    private TaskCompletionSource? _previewMount;
    private long _resumeMilliseconds;
    private int _previewUnloadCount;
    private bool _populating;

    internal J2meRiderPosePreview(FrameworkElement controls, ComboBox clip, ComboBox key, NumberBox phase, CheckBox mirror,
        Button playPause, TextBlock unavailable, ImagePreviewControl preview,
        Action<Func<Task>, Func<bool>> observe, Action updateExport)
    {
        _controls = controls;
        _clip = clip;
        _key = key;
        _phase = phase;
        _mirror = mirror;
        _playPause = playPause;
        _unavailable = unavailable;
        _preview = preview;
        _observe = observe;
        _updateExport = updateExport;
        clip.SelectionChanged += (_, _) => SelectClip();
        key.SelectionChanged += (_, _) => SelectKey();
        phase.ValueChanged += (_, _) => PhaseChanged();
        mirror.Checked += (_, _) => QueueRender();
        mirror.Unchecked += (_, _) => QueueRender();
        playPause.Click += (_, _) => TogglePlayback();
        preview.Loaded += (_, _) =>
        {
            var mount = _previewMount;
            _previewMount = null;
            mount?.TrySetResult();
            RefreshPlaybackButton();
            _updateExport();
        };
        preview.Unloaded += (_, _) =>
        {
            _previewUnloadCount++;
            PausePlayback();
            _updateExport();
        };
    }

    internal void Clear()
    {
        _selection = null;
        _displayed = null;
        var load = _loadCancellation;
        _loadCancellation = null;
        load?.Cancel();
        ResetPlayback();
        CancelRender();
        _controls.Visibility = Visibility.Collapsed;
        _clip.Items.Clear();
        _key.Items.Clear();
        _unavailable.Visibility = Visibility.Collapsed;
        RefreshPlaybackButton();
    }

    internal async Task<bool> LoadAsync(MeshFileEntry entry, Func<bool> isCurrent, CancellationToken token)
    {
        using var load = CancellationTokenSource.CreateLinkedTokenSource(token);
        _loadCancellation = load;
        IJ2meRiderPoseSource rider;
        try
        {
            var readToken = load.Token;
            rider = await Task.Run(() => J2meRiderRows.Open(entry, readToken), readToken);
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, load))
                _loadCancellation = null;
        }
        if (!isCurrent() || load.IsCancellationRequested)
            return false;

        _selection = new Selection(entry, rider, token);
        _populating = true;
        try
        {
            var timeLabel = rider.UsesMilliseconds ? "Models.ThawRider.Milliseconds" : "Models.PgRider.Phase";
            var facingLabel = rider.UsesMilliseconds ? "Models.ThawRider.AlternateFacing" : "Models.PgRider.Mirror";
            LiveText.SetKeys(_phase, $"Header={timeLabel};AutomationProperties.Name={timeLabel}");
            LiveText.SetKeys(_mirror, $"Content={facingLabel}");
            _phase.Minimum = rider.UsesMilliseconds ? int.MinValue : 0;
            _phase.Maximum = rider.UsesMilliseconds ? int.MaxValue : ushort.MaxValue;
            ComboBoxItem? initialClip = null;
            foreach (var id in rider.ClipIds)
            {
                var item = new ComboBoxItem
                {
                    Content = id.ToString(CultureInfo.CurrentCulture), Tag = id, IsEnabled = rider.GetInitialPhase(id).HasValue
                };
                _clip.Items.Add(item);
                if (id == rider.DefaultClipId)
                    initialClip = item;
            }
            _clip.SelectedItem = initialClip;
            SetKeyframes(rider, rider.DefaultClipId, rider.DefaultPhase);
            _phase.Value = rider.DefaultPhase;
            _mirror.IsChecked = false;
        }
        finally
        {
            _populating = false;
        }

        _controls.Visibility = Visibility.Visible;
        QueueRender();
        return true;
    }

    internal bool CanExport(MeshFileEntry? entry) => _preview.IsLoaded && _playback is null && _displayed is { } displayed &&
        ReferenceEquals(displayed.Selection.Entry, entry) && !displayed.Selection.Token.IsCancellationRequested;

    internal (IJ2meRiderPoseSource Source, int ClipId, bool Mirror, CancellationToken Token)? CaptureClipExport(
        MeshFileEntry? entry)
    {
        if (!_preview.IsLoaded || _playback is not null || _selection is not { Token.IsCancellationRequested: false } selection ||
            !ReferenceEquals(selection.Entry, entry) || _clip.SelectedItem is not ComboBoxItem { IsEnabled: true, Tag: int clip } ||
            !J2meRiderClipExporter.CanExport(selection.Rider, clip))
        {
            return null;
        }

        return (selection.Rider, clip, _mirror.IsChecked == true, selection.Token);
    }

    internal async Task SaveDisplayedAsync(MeshFileEntry entry, ScopedWindowWorkflowServices status)
    {
        if (!CanExport(entry) || _displayed is not { } displayed || entry.J2meRider is not { } rider)
        {
            return;
        }

        var state = displayed.State;
        var milliseconds = displayed.Selection.Rider.UsesMilliseconds;
        var unit = milliseconds ? "ms" : "phase";
        var alternateSuffix = milliseconds ? "_alt" : "_mirror";
        var name = FormattableString.Invariant(
            $"{rider.OwnerName}_rider_clip_{state.ClipId:D3}_{unit}_{state.Phase:D5}{(state.Mirror ? alternateSuffix : "")}");
        var token = displayed.Selection.Token;
        var path = await status.PickSaveFileAsync(name, "PNG image", [".png"], token);
        if (path is null || !ReferenceEquals(_selection, displayed.Selection) || token.IsCancellationRequested)
            return;

        await Task.Run(() => displayed.Selection.Rider.SavePng(path, displayed.Image, token), token);
        status.SetStatusResource("Status.MeshPngRendered", path);
    }

    private void SelectClip()
    {
        if (_populating || _selection is not { } selection || _clip.SelectedItem is not ComboBoxItem { Tag: int id } ||
            selection.Rider.GetInitialPhase(id) is not { } initialPhase)
            return;

        _populating = true;
        try
        {
            SetKeyframes(selection.Rider, id, initialPhase);
            _phase.Value = initialPhase;
        }
        finally
        {
            _populating = false;
        }
        QueueRender();
    }

    private void SetKeyframes(IJ2meRiderPoseSource rider, int id, int phase)
    {
        _key.Items.Clear();
        ComboBoxItem? selected = null;
        foreach (var key in rider.GetKeys(id))
        {
            var item = new ComboBoxItem
            {
                Content = key.Index.ToString(CultureInfo.CurrentCulture), Tag = key.Phase,
                IsEnabled = rider.SupportsPhase(id, key.Phase)
            };
            _key.Items.Add(item);
            if (selected is null && key.Phase == phase)
                selected = item;
        }
        _key.SelectedItem = selected;
    }

    private void SelectKey()
    {
        if (!_populating && _selection is not null && _key.SelectedItem is ComboBoxItem { Tag: int phase })
            _phase.Value = phase;
    }

    private void PhaseChanged()
    {
        if (_populating || _selection is null)
            return;

        SelectMatchingKey();
        QueueRender();
    }

    private void SelectMatchingKey()
    {
        if (_key.SelectedItem is not ComboBoxItem { Tag: int selected } || selected != _phase.Value)
        {
            _key.SelectedItem = _key.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is int keyPhase && keyPhase == _phase.Value && item.IsEnabled);
        }
    }

    private void QueueRender()
    {
        if (_populating || _selection is not { } selection || selection.Token.IsCancellationRequested)
            return;

        ResetPlayback();
        CancelRender();
        LiveText.Bind(_unavailable, TextBlock.TextProperty,
            selection.Rider.UsesMilliseconds ? "Models.ThawRider.Unavailable" : "Models.PgRider.Unavailable");
        _displayed = null;
        _updateExport();
        var phase = _phase.Value;
        if (_clip.SelectedItem is not ComboBoxItem { Tag: int clip } || phase < _phase.Minimum || phase > _phase.Maximum ||
            phase != Math.Truncate(phase) || !selection.Rider.SupportsPhase(clip, (int)phase))
        {
            _preview.Clear();
            _unavailable.Visibility = Visibility.Visible;
            RefreshPlaybackButton();
            return;
        }

        _unavailable.Visibility = Visibility.Collapsed;
        var state = new PoseState(clip, (int)phase, _mirror.IsChecked == true);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(selection.Token);
        _renderCancellation = cancellation;
        RefreshPlaybackButton();
        _observe(() => RenderAsync(selection, state, cancellation),
            () => ReferenceEquals(_selection, selection) && !cancellation.IsCancellationRequested);
    }

    private async Task RenderAsync(Selection selection, PoseState state, CancellationTokenSource cancellation)
    {
        using (cancellation)
        {
            var token = cancellation.Token;
            try
            {
                var image = await Task.Run(() => selection.Rider.Render(state.ClipId, state.Phase, state.Mirror, token), token);
                await DisplayAsync(selection, state, image, token);
            }
            catch (InvalidDataException) when (ReferenceEquals(_selection, selection) && !token.IsCancellationRequested)
            {
                _preview.Clear();
                _unavailable.Visibility = Visibility.Visible;
                throw;
            }
            finally
            {
                if (ReferenceEquals(_renderCancellation, cancellation))
                {
                    _renderCancellation = null;
                    RefreshPlaybackButton();
                }
            }
        }
    }

    /// <summary>Stops advancing time while allowing a pending display update to settle.</summary>
    internal void PausePlayback()
    {
        if (_playback is { } playback)
        {
            playback.PauseRequested = true;
            RefreshPlaybackButton();
        }
    }

    private void TogglePlayback()
    {
        if (_playback is not null)
        {
            PausePlayback();
            return;
        }
        if (_selection is not { } selection || selection.Token.IsCancellationRequested ||
            _renderCancellation is not null || !_preview.IsLoaded ||
            _clip.SelectedItem is not ComboBoxItem { Tag: int clip } || selection.Rider.GetClipTiming(clip) is not { } timing)
        {
            return;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(selection.Token);
        var token = cancellation.Token;
        var playback = new Playback(selection, timing, clip, _mirror.IsChecked == true, cancellation);
        _playback = playback;
        _unavailable.Visibility = Visibility.Collapsed;
        RefreshPlaybackButton();
        _updateExport();
        _observe(() => PlayAsync(playback),
            () => ReferenceEquals(_selection, selection) && !token.IsCancellationRequested);
    }

    private async Task PlayAsync(Playback playback)
    {
        using var cancellation = playback.Cancellation;
        var token = cancellation.Token;
        var startMilliseconds = _resumeMilliseconds;
        var clock = Stopwatch.StartNew();
        int? previousPhase = null;
        try
        {
            while (!playback.PauseRequested && !token.IsCancellationRequested && _preview.IsLoaded)
            {
                var elapsed = startMilliseconds + clock.ElapsedMilliseconds;
                var (phase, complete) = playback.Timing.Sample(elapsed);
                if (phase != previousPhase)
                {
                    var state = new PoseState(playback.Clip, phase, playback.Mirror);
                    var image = await Task.Run(() => playback.Selection.Rider.RenderPlaybackFrame(
                        state.ClipId, state.Phase, state.Mirror, token), token);
                    if (playback.PauseRequested || token.IsCancellationRequested || !_preview.IsLoaded ||
                        !await DisplayAsync(playback.Selection, state, image, token, duringPlayback: true) ||
                        token.IsCancellationRequested)
                    {
                        break;
                    }
                    previousPhase = phase;
                    _resumeMilliseconds = complete ? 0 : elapsed;
                    _populating = true;
                    try
                    {
                        _phase.Value = phase;
                        SelectMatchingKey();
                    }
                    finally
                    {
                        _populating = false;
                    }
                }
                if (complete)
                {
                    break;
                }
                // Sample elapsed time after rendering instead of queuing intermediate frames.
                await Task.Delay(33, token);
            }
        }
        catch (InvalidDataException) when (ReferenceEquals(_playback, playback) && !token.IsCancellationRequested)
        {
            LiveText.Bind(_unavailable, TextBlock.TextProperty, "Models.PgRider.PlaybackUnavailable");
            _unavailable.Visibility = Visibility.Visible;
            throw;
        }
        finally
        {
            if (ReferenceEquals(_playback, playback))
            {
                _playback = null;
                RefreshPlaybackButton();
                _updateExport();
            }
        }
    }

    private async Task<bool> DisplayAsync(Selection selection, PoseState state, DecodedImage image, CancellationToken token,
        bool duringPlayback = false)
    {
        if (!ReferenceEquals(_selection, selection) || token.IsCancellationRequested)
            return false;

        var unloadCount = _previewUnloadCount;
        _preview.SetSource(image, preserveViewport: true);
        var frameReady = await WaitForFrameAsync(duringPlayback ? unloadCount : null, token);
        if (!ReferenceEquals(_selection, selection) || token.IsCancellationRequested)
            return false;

        if (!frameReady || duringPlayback && unloadCount != _previewUnloadCount)
        {
            await RestoreDisplayedAsync(token);
            return false;
        }
        if (_preview.ChannelError is { } failure)
        {
            _displayed = null;
            throw new InvalidDataException("The rider pose could not be displayed.", failure);
        }
        _displayed = new DisplayedPose(selection, state, image);
        if (!duringPlayback)
            _updateExport();
        return true;
    }

    private async Task RestoreDisplayedAsync(CancellationToken token)
    {
        if (_displayed is { } previous)
        {
            _preview.SetSource(previous.Image, preserveViewport: true);
            await WaitForFrameAsync(null, token);
            if (!token.IsCancellationRequested && _preview.ChannelError is not null)
                _displayed = null;
        }
        else
        {
            _preview.Clear();
        }
    }

    private async Task<bool> WaitForFrameAsync(int? playbackMount, CancellationToken token)
    {
        // A suspended worker can finish before the mounted control presents its replacement bitmap.
        while (playbackMount is null || playbackMount == _previewUnloadCount)
        {
            if (!_preview.IsLoaded)
            {
                _previewMount ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await _previewMount.Task.WaitAsync(token);
                continue;
            }

            var unloadCount = _previewUnloadCount;
            var update = _preview.ChannelUpdate;
            await update.WaitAsync(token);
            if (_preview.IsLoaded && unloadCount == _previewUnloadCount && ReferenceEquals(update, _preview.ChannelUpdate))
                return true;
        }
        return false;
    }

    private void RefreshPlaybackButton()
    {
        var playing = _playback is { PauseRequested: false };
        var resource = playing ? "Playback.Pause" : "Playback.Play";
        LiveText.SetKeys(_playPause, $"Content={resource};AutomationProperties.Name={resource}");
        _playPause.IsEnabled = playing || _playback is null && _renderCancellation is null && _preview.IsLoaded &&
            _selection is { Token.IsCancellationRequested: false } selection &&
            _clip.SelectedItem is ComboBoxItem { Tag: int clip } && selection.Rider.GetClipTiming(clip) is not null;
    }

    private void ResetPlayback()
    {
        var playback = _playback;
        _playback = null;
        _resumeMilliseconds = 0;
        playback?.Cancellation.Cancel();
    }

    private void CancelRender()
    {
        var previous = _renderCancellation;
        _renderCancellation = null;
        previous?.Cancel();
    }

    private readonly record struct PoseState(int ClipId, int Phase, bool Mirror);

    private sealed record Selection(MeshFileEntry Entry, IJ2meRiderPoseSource Rider, CancellationToken Token);

    private sealed record DisplayedPose(Selection Selection, PoseState State, DecodedImage Image);

    private sealed record Playback(Selection Selection, J2meRiderClipTiming Timing, int Clip, bool Mirror,
        CancellationTokenSource Cancellation)
    {
        internal bool PauseRequested { get; set; }
    }
}
