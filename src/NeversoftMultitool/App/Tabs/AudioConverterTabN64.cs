using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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

    /// <summary>Localizes the selected unavailable reference while keeping its original diagnostic and identity intact.</summary>
    /// <param name="sample">The exact selected N64 reference, rejected if source replacement changes selection.</param>
    private void ShowUnavailableSample(AudioSampleEntry sample)
    {
        if (_disposed || !_sourceReady || !ReferenceEquals(_browser.SelectedEntry, sample))
        {
            return;
        }
        ClearPreview();
        if (_disposed || !_sourceReady || !ReferenceEquals(_browser.SelectedEntry, sample))
        {
            return;
        }
        PreviewPlaceholderText.Visibility = Visibility.Collapsed;
        BindSamplePreviewName(sample);
        LiveText.Bind(PreviewInfoText, TextBlock.TextProperty, "AudioPreview.N64Notice");
        if (sample.UnavailableReason is { } reason)
        {
            LiveText.Bind(PreviewErrorText, TextBlock.TextProperty, "AudioPreview.UnavailableReferenceDiagnostic", reason);
        }
        else
        {
            LiveText.Bind(PreviewErrorText, TextBlock.TextProperty, "AudioPreview.UnavailableReference");
        }
        PreviewErrorText.Visibility = Visibility.Visible;
        AudioIcon.Visibility = Visibility.Visible;
        PreviewLoading.IsActive = false;
    }
}
