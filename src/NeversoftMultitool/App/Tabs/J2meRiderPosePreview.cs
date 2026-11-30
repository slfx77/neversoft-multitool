// SPDX-License-Identifier: 0BSD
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
    private readonly TextBlock _unavailable;
    private readonly ImagePreviewControl _preview;
    private readonly Action<Func<Task>, Func<bool>> _observe;
    private readonly Action _updateExport;
    private Selection? _selection;
    private DisplayedPose? _displayed;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _renderCancellation;
    private bool _populating;

    internal J2meRiderPosePreview(FrameworkElement controls, ComboBox clip, ComboBox key, NumberBox phase, CheckBox mirror,
        TextBlock unavailable, ImagePreviewControl preview, Action<Func<Task>, Func<bool>> observe, Action updateExport)
    {
        _controls = controls;
        _clip = clip;
        _key = key;
        _phase = phase;
        _mirror = mirror;
        _unavailable = unavailable;
        _preview = preview;
        _observe = observe;
        _updateExport = updateExport;
        clip.SelectionChanged += (_, _) => SelectClip();
        key.SelectionChanged += (_, _) => SelectKey();
        phase.ValueChanged += (_, _) => PhaseChanged();
        mirror.Checked += (_, _) => QueueRender();
        mirror.Unchecked += (_, _) => QueueRender();
    }

    internal void Clear()
    {
        _selection = null;
        _displayed = null;
        var load = _loadCancellation;
        _loadCancellation = null;
        load?.Cancel();
        CancelRender();
        _controls.Visibility = Visibility.Collapsed;
        _clip.Items.Clear();
        _key.Items.Clear();
        _unavailable.Visibility = Visibility.Collapsed;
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

    internal bool CanExport(MeshFileEntry? entry) => _displayed is { } displayed &&
        ReferenceEquals(displayed.Selection.Entry, entry) && !displayed.Selection.Token.IsCancellationRequested;

    internal async Task SaveDisplayedAsync(MeshFileEntry entry, ScopedWindowWorkflowServices status)
    {
        if (!CanExport(entry) || _displayed is not { } displayed)
            return;

        var stem = Path.GetFileNameWithoutExtension(entry.Source.EntryName);
        var state = displayed.State;
        var suffix = state.Mirror ? "_mirror" : "";
        var name = FormattableString.Invariant($"{stem}_rider_clip_{state.ClipId:D3}_phase_{state.Phase:D5}{suffix}");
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

        if (_key.SelectedItem is not ComboBoxItem { Tag: int selected } || selected != _phase.Value)
        {
            _key.SelectedItem = _key.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is int keyPhase && keyPhase == _phase.Value && item.IsEnabled);
        }
        QueueRender();
    }

    private void QueueRender()
    {
        if (_populating || _selection is not { } selection || selection.Token.IsCancellationRequested)
            return;

        CancelRender();
        _displayed = null;
        _updateExport();
        var phase = _phase.Value;
        if (_clip.SelectedItem is not ComboBoxItem { Tag: int clip } || phase is not (>= 0 and <= 65535) ||
            phase != Math.Truncate(phase) || !selection.Rider.SupportsPhase(clip, (int)phase))
        {
            _preview.Clear();
            _unavailable.Visibility = Visibility.Visible;
            return;
        }

        _unavailable.Visibility = Visibility.Collapsed;
        var state = new PoseState(clip, (int)phase, _mirror.IsChecked == true);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(selection.Token);
        _renderCancellation = cancellation;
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
                if (!ReferenceEquals(_selection, selection) || token.IsCancellationRequested)
                    return;

                _preview.SetSource(image, preserveViewport: true);
                await _preview.ChannelUpdate.WaitAsync(token);
                if (!ReferenceEquals(_selection, selection) || token.IsCancellationRequested)
                    return;
                if (_preview.ChannelError is { } failure)
                    throw new InvalidDataException("The rider pose could not be displayed.", failure);
                _displayed = new DisplayedPose(selection, state, image);
                _updateExport();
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
                    _renderCancellation = null;
            }
        }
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
}
