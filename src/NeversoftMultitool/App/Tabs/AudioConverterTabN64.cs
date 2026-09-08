using Microsoft.UI.Xaml;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool;

public sealed partial class AudioConverterTab
{
    private CancellationToken BeginAudioScan()
    {
        _scanCts.Cancel();
        _scanCts.Dispose();
        _scanCts = new CancellationTokenSource();
        _expandRequestVersion++;
        _conversionController.CancelCurrent();
        CancelAudioMetadataProbe();
        ClearPreview();
        ReleaseN64Sessions();
        _previewCache.Clear();
        _childLoads.Clear();
        _items.Clear();
        _parentFiles.Clear();
        return _scanCts.Token;
    }

    private void ReleaseN64Sessions()
    {
        foreach (var parent in _parentFiles)
        {
            parent.N64Session?.Dispose();
            if (parent.N64Session != null)
            {
                parent.CachedChildren = null;
            }
        }
    }

    private bool IsCurrentPreview(IListEntry item, CancellationTokenSource cts, CancellationToken token) =>
        !_disposed && !token.IsCancellationRequested && ReferenceEquals(_previewCts, cts)
        && ReferenceEquals(FilesListView.SelectedItem, item);

    private void ShowUnavailableSample(AudioSampleEntry sample)
    {
        ClearPreview();
        PreviewPlaceholderText.Visibility = Visibility.Collapsed;
        PreviewFileNameText.Text = $"{sample.ParentFileName} — {sample.IndexDisplay}";
        PreviewInfoText.Text = N64AudioOutput.FidelityNotice;
        PreviewErrorText.Text = sample.UnavailableReason ?? "This reference cannot be rendered in isolation.";
        PreviewErrorText.Visibility = Visibility.Visible;
        AudioIcon.Visibility = Visibility.Visible;
        PreviewLoading.IsActive = false;
        PlayPauseButton.IsEnabled = false;
        StopButton.IsEnabled = false;
    }
}
