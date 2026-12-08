// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Localization;

namespace NeversoftMultitool;

/// <summary>
///     The line below the Files table: "n items" or "shown of total items", or a note in their place ("Listing x...",
///     "Opening x...", a failed open) until the rows change.
/// </summary>
/// <remarks>Use on the UI thread. Nothing is shown before the window's language is connected.</remarks>
internal sealed class FilesCountLine
{
    private readonly TextBlock _line;
    private LocalizationController? _localization;

    /// <summary>Attaches the line.</summary>
    /// <param name="line">The text below the table.</param>
    /// <exception cref="ArgumentNullException">The line is null.</exception>
    internal FilesCountLine(TextBlock line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _line = line;
    }

    /// <summary>Uses the window's language from now on.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization) => _localization ??= localization;

    /// <summary>Shows a note in place of the count.</summary>
    /// <param name="note">The note, resolved in the window's live language.</param>
    internal void ShowNote(DocumentText note) =>
        _localization?.Bind(_line, TextBlock.TextProperty, catalog => note.Resolve(catalog));

    /// <summary>Shows the count of the rows, or nothing while no source is listed.</summary>
    /// <param name="listed">Whether a source is listed.</param>
    /// <param name="shown">The rows search and the type filter show.</param>
    /// <param name="total">The rows the level lists.</param>
    internal void ShowCount(bool listed, int shown, int total)
    {
        if (_localization is not { } localization)
        {
            return;
        }

        if (!listed)
        {
            localization.SetRaw(_line, TextBlock.TextProperty, string.Empty);
        }
        else if (shown == total)
        {
            localization.Bind(_line, TextBlock.TextProperty, "Files.Status.Count", total);
        }
        else
        {
            localization.Bind(_line, TextBlock.TextProperty, "Files.Status.Filtered", shown, total);
        }
    }
}
