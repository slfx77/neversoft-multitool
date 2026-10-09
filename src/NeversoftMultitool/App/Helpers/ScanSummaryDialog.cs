#if WINDOWS_GUI
using Microsoft.UI.Xaml;
using Slfx77.Multitool.WinUI.Dialogs;
using DisplayLocalization = Slfx77.Multitool.WinUI.Localization.Localization;

namespace NeversoftMultitool;

/// <summary>Adapts the existing application scanner results to the shared native decision dialog.</summary>
/// <remarks>Scanners, publication policy, source ownership and cancellation remain with the caller.</remarks>
public static class ScanSummaryDialog
{
    /// <summary>Shows the shared unsupported-file decision, or accepts immediately when no decision is needed.</summary>
    /// <param name="xamlRoot">The retained application root whose existing localization owner is borrowed.</param>
    /// <param name="supportedCount">The scanner's count of supported entries.</param>
    /// <param name="unsupportedFiles">Original filenames and format-specific reasons, preserved without translation.</param>
    /// <param name="cancellationToken">Dismisses the decision when the source or window retires.</param>
    /// <returns>Whether the still-current scan was accepted with Continue.</returns>
    /// <exception cref="ArgumentNullException">The unsupported list or required native root is null.</exception>
    /// <exception cref="InvalidOperationException">The native root has no window-owned localization controller.</exception>
    /// <exception cref="OperationCanceledException">The caller has canceled before dialog admission.</exception>
    public static Task<bool> ShowIfNeeded(
        XamlRoot xamlRoot,
        int supportedCount,
        IReadOnlyList<UnsupportedFile> unsupportedFiles,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(unsupportedFiles);
        if (unsupportedFiles.Count == 0)
        {
            return Task.FromResult(true);
        }

        ArgumentNullException.ThrowIfNull(xamlRoot);
        var localization = DisplayLocalization.GetContext(xamlRoot.Content)
            ?? throw new InvalidOperationException("Scan decisions require the existing window localization owner.");
        return Slfx77.Multitool.WinUI.Dialogs.ScanSummaryDialog.ShowIfNeeded(
            xamlRoot, localization, supportedCount,
            [.. unsupportedFiles.Select(static file => new ScanSummaryEntry(file.FileName, file.Reason))],
            cancellationToken);
    }

    /// <summary>Retains the existing scanner contract while shared controls receive copied presentation values.</summary>
    /// <param name="FileName">The original source filename.</param>
    /// <param name="Reason">The scanner's original reason; game interpretation remains application-owned.</param>
    public record UnsupportedFile(string FileName, string Reason);
}
#endif
