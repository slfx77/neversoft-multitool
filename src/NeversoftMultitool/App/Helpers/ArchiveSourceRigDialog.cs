using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Animation;
using DisplayLocalization = Slfx77.Multitool.WinUI.Localization.Localization;

namespace NeversoftMultitool;

/// <summary>Single-selection browser for source-rig entries already catalogued in place.</summary>
internal static class ArchiveSourceRigDialog
{
    /// <summary>Shows original rig candidates with live captions from the existing window localization owner.</summary>
    /// <param name="xamlRoot">The retained native root whose localization owner is borrowed without disposal.</param>
    /// <param name="candidates">Original catalog occurrences displayed without translating their names.</param>
    /// <param name="cancellationToken">The caller's existing source or action token, which dismisses the dialog.</param>
    /// <param name="titleKey">The application resource key for the complete dialog title.</param>
    /// <returns>The selected original candidate, or null on dismissal or cancellation.</returns>
    /// <exception cref="ArgumentNullException">A required root or candidate list is null.</exception>
    /// <exception cref="ArgumentException">The title resource key is blank.</exception>
    /// <exception cref="InvalidOperationException">The root has no existing window localization owner.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled before dialog admission.</exception>
    public static async Task<ArchiveSourceRigCandidate?> ShowAsync(
        XamlRoot xamlRoot,
        IReadOnlyList<ArchiveSourceRigCandidate> candidates,
        CancellationToken cancellationToken,
        string titleKey = "Models.SourceRig.ArchiveTitle")
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentException.ThrowIfNullOrWhiteSpace(titleKey);
        cancellationToken.ThrowIfCancellationRequested();
        var localization = DisplayLocalization.GetContext(xamlRoot.Content)
            ?? throw new InvalidOperationException("Archive rig decisions require the existing window localization owner.");

        var list = new ListView
        {
            ItemsSource = candidates,
            DisplayMemberPath = nameof(ArchiveSourceRigCandidate.DisplayName),
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 420,
            MinWidth = 520
        };
        var dialog = new ContentDialog
        {
            Content = list,
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            XamlRoot = xamlRoot
        };
        localization.Bind(dialog, ContentDialog.TitleProperty, titleKey);
        localization.Bind(dialog, ContentDialog.PrimaryButtonTextProperty, "Models.SourceRig.UseSelected");
        localization.Bind(dialog, ContentDialog.CloseButtonTextProperty, "UI.Cancel");
        list.SelectionChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = list.SelectedItem is ArchiveSourceRigCandidate;

        var dispatcher = dialog.DispatcherQueue;
        await using var registration = cancellationToken.Register(() =>
            dispatcher.TryEnqueue(() => dialog.Hide()));

        try
        {
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary
                   && !cancellationToken.IsCancellationRequested
                ? list.SelectedItem as ArchiveSourceRigCandidate
                : null;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
