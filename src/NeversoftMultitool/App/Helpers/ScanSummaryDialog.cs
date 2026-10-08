#if WINDOWS_GUI
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace NeversoftMultitool;

/// <summary>
///     Shows a pre-scan summary dialog when unsupported files are detected.
///     Returns true if the user wants to continue with supported files only.
/// </summary>
public static class ScanSummaryDialog
{
    /// <summary>
    ///     Shows the dialog if there are unsupported files. Returns true to continue, false to cancel.
    ///     If no unsupported files, returns true immediately (no dialog shown).
    /// </summary>
    /// <param name="xamlRoot">The retained window root hosting the dialog.</param>
    /// <param name="supportedCount">The count of supported entries from this scan.</param>
    /// <param name="unsupportedFiles">Unsupported entries and their format-specific reasons.</param>
    /// <param name="cancellationToken">Dismisses the dialog when its scan or window is retired.</param>
    /// <returns>Whether the still-current scan was accepted.</returns>
    /// <exception cref="OperationCanceledException">The scan was already canceled before dialog admission.</exception>
    public static async Task<bool> ShowIfNeeded(
        XamlRoot xamlRoot,
        int supportedCount,
        IReadOnlyList<UnsupportedFile> unsupportedFiles,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (unsupportedFiles.Count == 0)
        {
            return true;
        }

        var listItems = new StackPanel { Spacing = 4 };
        foreach (var file in unsupportedFiles)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8
            };
            item.Children.Add(new TextBlock
            {
                Text = file.FileName,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 250
            });
            item.Children.Add(new TextBlock
            {
                Text = file.Reason,
                Foreground =
                    (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            listItems.Children.Add(item);
        }

        var scrollViewer = new ScrollViewer
        {
            Content = listItems,
            MaxHeight = 200,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = $"Ready to process: {supportedCount} files"
        });

        var warningHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        warningHeader.Children.Add(new FontIcon
        {
            Glyph = "\uE7BA",
            FontSize = 16,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
        });
        warningHeader.Children.Add(new TextBlock
        {
            Text = $"Unsupported files ({unsupportedFiles.Count}):",
            FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(warningHeader);
        content.Children.Add(scrollViewer);

        var dialog = new ContentDialog
        {
            Title = "Scan Summary",
            Content = content,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        var dispatcher = dialog.DispatcherQueue;
        // Keep the queue callback managed: a delegate targeting the projected WinRT Hide method
        // can be marshaled as the dialog's COM identity instead of a DispatcherQueueHandler.
        using var registration = cancellationToken.Register(() => dispatcher.TryEnqueue(() => dialog.Hide()));
        var result = await dialog.ShowAsync();
        return !cancellationToken.IsCancellationRequested && result == ContentDialogResult.Primary;
    }

    public record UnsupportedFile(string FileName, string Reason);
}
#endif
