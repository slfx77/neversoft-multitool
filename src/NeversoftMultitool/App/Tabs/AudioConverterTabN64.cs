using Microsoft.UI.Xaml;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool;

public sealed partial class AudioConverterTab
{
    /// <summary>Rejects completion from a replaced source, canceled request or former selected row.</summary>
    /// <param name="item">The original selected row.</param>
    /// <param name="generation">The original presentation identity, independent of Shared's request ownership.</param>
    /// <param name="token">Its source-linked cancellation token.</param>
    /// <returns>Whether the request still owns the visible preview.</returns>
    private bool IsCurrentPreview(IListEntry item, long generation, CancellationToken token) =>
        _sourceReady && _source is { } source && IsCurrent(source) && !token.IsCancellationRequested && generation == _previewGeneration
        && ReferenceEquals(_browser.SelectedEntry, item);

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
    }
}
