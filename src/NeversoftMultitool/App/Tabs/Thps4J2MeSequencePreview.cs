// SPDX-License-Identifier: 0BSD
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.WinUI.Images;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

internal sealed class Thps4J2MeSequencePreview
{
    private readonly Panel _panel;
    private readonly ComboBox _sequence;
    private readonly ComboBox _step;
    private readonly ImagePreviewControl _preview;
    private readonly Func<ScopedWindowWorkflowServices?> _status;
    private Thps4J2MeTextureSet? _sheet;
    private CancellationToken _sourceToken;
    private bool _updatingControls;

    internal Thps4J2MeSequencePreview(Panel panel, ComboBox sequence, ComboBox step, Button save,
        ImagePreviewControl preview, Func<ScopedWindowWorkflowServices?> status)
    {
        _panel = panel;
        _sequence = sequence;
        _step = step;
        _preview = preview;
        _status = status;
        sequence.SelectionChanged += (_, _) => SelectSequence(preserveViewport: true);
        step.SelectionChanged += (_, _) => ShowStep(preserveViewport: true);
        save.Click += SaveStep;
    }

    internal void Clear()
    {
        _sheet = null;
        _panel.Visibility = Visibility.Collapsed;
    }

    internal void Show(Thps4J2MeTextureSet sheet, CancellationToken sourceToken)
    {
        _sheet = null;
        _sequence.ItemsSource = Enumerable.Range(0, sheet.Sequences.Count).ToArray();
        _sequence.SelectedIndex = 0;
        _sourceToken = sourceToken;
        _sheet = sheet;
        SelectSequence(preserveViewport: false);
        if (ReferenceEquals(_sheet, sheet))
        {
            _panel.Visibility = Visibility.Visible;
        }
    }

    private void SelectSequence(bool preserveViewport)
    {
        if (_sheet is null || _sequence.SelectedItem is not int sequence)
        {
            return;
        }
        _updatingControls = true;
        try
        {
            _step.ItemsSource = Enumerable.Range(0, _sheet.Sequences[sequence].Frames.Count).ToArray();
            _step.SelectedIndex = 0;
        }
        finally
        {
            _updatingControls = false;
        }
        ShowStep(preserveViewport);
    }

    private void ShowStep(bool preserveViewport)
    {
        if (!_updatingControls && _sheet is { } sheet && _sequence.SelectedItem is int sequence &&
            _step.SelectedItem is int step)
        {
            _preview.SetSource(sheet.RenderStep(sequence, step), preserveViewport);
        }
    }

    private async void SaveStep(object sender, RoutedEventArgs args)
    {
        if (_sheet is not { } sheet || _sequence.SelectedItem is not int sequence ||
            _step.SelectedItem is not int step || _status() is not { } status)
        {
            return;
        }
        var token = _sourceToken;
        try
        {
            var path = await status.PickSaveFileAsync($"{sheet.Stem}_seq_{sequence:D3}_step_{step:D3}",
                "PNG image", [".png"], token);
            if (path is null || !ReferenceEquals(_sheet, sheet))
            {
                return;
            }
            await Task.Run(() => sheet.ExportStep(path, sequence, step, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (ReferenceEquals(_sheet, sheet))
            {
                status.SetStatusResource("Status.TextureExtractionFailed", error.Message);
            }
        }
    }
}
