// SPDX-License-Identifier: 0BSD
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

internal sealed class GbcThps3SequencePreview
{
    private readonly Panel _panel;
    private readonly ComboBox _clip;
    private readonly ComboBox _step;
    private readonly ImagePreviewControl _preview;
    private readonly Func<ScopedWindowWorkflowServices?> _status;
    private AssetSource? _source;
    private CancellationToken _sourceToken;
    private bool _updatingStep;

    internal GbcThps3SequencePreview(Panel panel, ComboBox clip, ComboBox step, Button saveStep,
        ImagePreviewControl preview, Func<ScopedWindowWorkflowServices?> status)
    {
        _panel = panel;
        _clip = clip;
        _step = step;
        _preview = preview;
        _status = status;
        clip.SelectionChanged += (_, _) => SelectClip(preserveViewport: true);
        step.SelectionChanged += (_, _) => ShowStep(preserveViewport: true);
        saveStep.Click += SaveStep;
    }

    internal void Show(AssetSource source, IReadOnlyList<GbcThps3SpriteStepSequence.PreviewClip> clips,
        CancellationToken sourceToken)
    {
        _source = null;
        _clip.ItemsSource = clips;
        _clip.SelectedIndex = 0;
        _source = source;
        _sourceToken = sourceToken;
        SelectClip(preserveViewport: false);
        if (ReferenceEquals(_source, source) && !sourceToken.IsCancellationRequested)
        {
            _panel.Visibility = Visibility.Visible;
        }
    }

    internal void Clear()
    {
        _source = null;
        _clip.ItemsSource = null;
        _step.ItemsSource = null;
        _panel.Visibility = Visibility.Collapsed;
    }

    private void SelectClip(bool preserveViewport)
    {
        if (_source is null || _clip.SelectedItem is not GbcThps3SpriteStepSequence.PreviewClip clip)
        {
            return;
        }

        _updatingStep = true;
        try
        {
            _step.ItemsSource = Enumerable.Range(0, clip.Sequence.StepCount).ToArray();
            _step.SelectedIndex = 0;
        }
        finally
        {
            _updatingStep = false;
        }

        ShowStep(preserveViewport);
    }

    private void ShowStep(bool preserveViewport)
    {
        if (_updatingStep || _source is null || _clip.SelectedItem is not GbcThps3SpriteStepSequence.PreviewClip clip ||
            _step.SelectedItem is not int step || _sourceToken.IsCancellationRequested)
        {
            return;
        }

        var token = _sourceToken;
        try
        {
            _preview.SetSource(clip.Sequence.RenderStep(step, token), preserveViewport);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async void SaveStep(object sender, RoutedEventArgs args)
    {
        if (_source is not { } source || _clip.SelectedItem is not GbcThps3SpriteStepSequence.PreviewClip clip ||
            _step.SelectedItem is not int step || _status() is not { } status)
        {
            return;
        }

        var token = _sourceToken;
        bool IsCurrent() => ReferenceEquals(_source, source) && ReferenceEquals(_clip.SelectedItem, clip) &&
                            _step.SelectedItem is int selected && selected == step && _sourceToken == token;
        var exportStatus = status.WithStatusAuthority(IsCurrent, token);
        var original = source is ArchiveAssetSource member ? member.Backend.ArchivePath : source.FileSystemPath;
        try
        {
            var name = FormattableString.Invariant(
                $"{Path.GetFileNameWithoutExtension(source.EntryName)}_clip_{clip.Address:X4}_step_{step:D3}");
            var path = await status.PickSaveFileAsync(name, "PNG", [".png"], token);
            if (path is null || !IsCurrent())
            {
                return;
            }

            await Task.Run(() => clip.Sequence.WriteStepPng(path, step, original, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            exportStatus.SetStatusResource("Status.TextureExtractionFailed", error.Message);
        }
    }
}
