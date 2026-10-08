using Microsoft.UI.Xaml;
using Slfx77.Multitool.WinUI.Playback;
using Microsoft.UI.Xaml.Controls;

namespace NeversoftMultitool;

internal sealed class VideoPreviewView
{
    public required ProgressRing PreviewLoading { get; init; }
    public required UIElement VideoPlaceholderPanel { get; init; }
    public required TextBlock PreviewFileNameText { get; init; }
    public required TextBlock PreviewInfoText { get; init; }
    public required TextBlock PreviewErrorText { get; init; }
    public required NativeMediaPreview VideoPlayer { get; init; }
    public required string TempDir { get; init; }
}
