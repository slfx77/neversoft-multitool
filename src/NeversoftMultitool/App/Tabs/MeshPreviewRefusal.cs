// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool;

/// <summary>
///     Says why the Models, Levels and Files preview shows no native picture: as the message on the native host
///     (<c>NativeScenePreview.SetMessage</c>) when nothing is drawn, or as the line under the compatibility viewer's
///     picture while that viewer still draws the row.
/// </summary>
/// <remarks>
///     <para>
///         A request is published only when a picture is drawn: the native one, or the compatibility viewer's after it
///         loaded the encoded file (<see cref="IsPublished" />). A row without encoded geometry, or with a
///         compatibility viewer that could not start (a machine without the WebView2 runtime), publishes nothing; the
///         native host then says why instead of leaving the pane blank, and the export and capture commands that need
///         a picture stay off.
///     </para>
///     <para>
///         Reasons are the native routes' own diagnostics and the readers' messages, shown as given; the sentences
///         around them are in the window's display language. No WinUI type is used, so tests link this file.
///     </para>
/// </remarks>
internal static class MeshPreviewRefusal
{
    /// <summary>
    ///     The sentence for a computer without the Microsoft Edge WebView2 Runtime, which the compatibility viewer needs.
    /// </summary>
    internal const string RuntimeMissingKey = "MeshPreview.Reason.ViewerRuntimeMissing";

    /// <summary>The sentence for a compatibility viewer that could not start and gave no cause.</summary>
    internal const string UnknownStartFailureKey = "MeshPreview.Reason.ViewerUnavailableUnknown";

    /// <summary>What the compatibility path shows for a row the native view did not draw.</summary>
    internal enum Outcome
    {
        /// <summary>The compatibility viewer loaded the encoded file and draws it.</summary>
        Drawn,

        /// <summary>There is no encoded geometry, so nothing can be drawn.</summary>
        NoGeometry,

        /// <summary>There is encoded geometry, but the compatibility viewer could not start.</summary>
        ViewerUnavailable,

        /// <summary>Preparation, or the fallback after a native failure, failed.</summary>
        Failed
    }

    /// <summary>Decides what the compatibility path can show.</summary>
    /// <param name="hasGeometry">Whether an encoded file with geometry exists.</param>
    /// <param name="viewerAvailable">Whether the compatibility viewer started.</param>
    /// <returns>Drawn only when both hold; no geometry before an unavailable viewer, as the viewer is never asked then.</returns>
    internal static Outcome Compatibility(bool hasGeometry, bool viewerAvailable)
    {
        if (!hasGeometry)
        {
            return Outcome.NoGeometry;
        }

        return viewerAvailable ? Outcome.Drawn : Outcome.ViewerUnavailable;
    }

    /// <summary>Decides whether a request counts as published: a picture is drawn.</summary>
    /// <param name="nativeShown">Whether a native host adopted and shows the row.</param>
    /// <param name="compatibility">What the compatibility path showed, or null when it was not taken.</param>
    /// <returns>True for a native picture or a drawn compatibility picture only.</returns>
    internal static bool IsPublished(bool nativeShown, Outcome? compatibility)
    {
        return nativeShown || compatibility == Outcome.Drawn;
    }

    /// <summary>Joins why the native view did not take the row: the level view's decline, then the adapter's reason.</summary>
    /// <param name="strings">The window's display-language catalog.</param>
    /// <param name="decline">The native PS2 level view's decline.</param>
    /// <param name="declineDetail">The reader's message or the BSP route's reason, for the declines that carry one.</param>
    /// <param name="adapterReason">The native adapter's own reason, or null.</param>
    /// <returns>One line per reason, or null when none is known.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The decline is not defined.</exception>
    internal static string? Reason(IStringCatalog strings, MeshPreviewDecline decline, string? declineDetail,
        string? adapterReason)
    {
        ArgumentNullException.ThrowIfNull(strings);
        var declined = decline switch
        {
            MeshPreviewDecline.None => null,
            MeshPreviewDecline.LevelObjectsHidden => strings.GetString("MeshPreview.Decline.LevelObjectsHidden"),
            MeshPreviewDecline.CollisionOverlayShown => strings.GetString("MeshPreview.Decline.CollisionOverlay"),
            MeshPreviewDecline.ExplicitTexturePath => strings.GetString("MeshPreview.Decline.TexturePath"),
            MeshPreviewDecline.NoDrawableGeometry => strings.GetString("MeshPreview.Decline.NoGeometry"),
            MeshPreviewDecline.InputFailure => strings.Format("MeshPreview.Decline.InputFailure", declineDetail ?? ""),
            MeshPreviewDecline.RouteRefused => strings.Format("MeshPreview.Decline.Refused", declineDetail ?? ""),
            _ => throw new ArgumentOutOfRangeException(nameof(decline), decline, "The decline is not defined.")
        };
        var lines = new List<string>();
        Add(lines, declined);
        Add(lines, adapterReason);
        return Join(lines);
    }

    /// <summary>Gets the line under the compatibility viewer's picture.</summary>
    /// <param name="strings">The window's display-language catalog.</param>
    /// <param name="description">The row's description, as the viewer showed it before.</param>
    /// <param name="reason">Why the native view did not take the row, or null.</param>
    /// <returns>
    ///     The description, then the reason on the next line when one is known, introduced as the native view's
    ///     (not as a part left out, which <c>ScenePreviewMessage.NotDrawn</c> names).
    /// </returns>
    internal static string CompatibilityInfo(IStringCatalog strings, string description, string? reason)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(description);
        return string.IsNullOrWhiteSpace(reason)
            ? description
            : description + "\n" + strings.Format("MeshPreview.NativeViewReason", reason);
    }

    /// <summary>Gets the line that names a native failure, under a compatibility picture or in a message.</summary>
    /// <param name="strings">The window's display-language catalog.</param>
    /// <param name="failure">The failure's message.</param>
    /// <returns>The localized line.</returns>
    internal static string NativeFailure(IStringCatalog strings, string failure)
    {
        ArgumentNullException.ThrowIfNull(strings);
        return strings.Format("MeshPreview.Reason.NativeFailure", failure);
    }

    /// <summary>Builds the native host's message for a row that shows no picture.</summary>
    /// <param name="strings">The window's display-language catalog.</param>
    /// <param name="outcome">What the compatibility path could show; never <see cref="Outcome.Drawn" />.</param>
    /// <param name="reason">Why the native view did not take the row (<see cref="Reason" />), or null.</param>
    /// <param name="error">The preparation's own diagnostic or the failure's message, or null.</param>
    /// <param name="nativeFailure">The native view's failure message, or null.</param>
    /// <param name="viewerFailure">
    ///     Why the compatibility viewer could not start, the failure's own message, or null when unknown.
    /// </param>
    /// <param name="viewerRuntimeMissing">
    ///     Whether the viewer could not start because the computer has no WebView2 Runtime; that is said in place of
    ///     <paramref name="viewerFailure" />.
    /// </param>
    /// <returns>The summary and the reasons, one per line, without duplicates.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The outcome is drawn or not defined.</exception>
    internal static ScenePreviewMessage Describe(IStringCatalog strings, Outcome outcome, string? reason,
        string? error, string? nativeFailure, string? viewerFailure, bool viewerRuntimeMissing = false)
    {
        ArgumentNullException.ThrowIfNull(strings);
        var lines = new List<string>();
        string summary;
        switch (outcome)
        {
            case Outcome.NoGeometry:
                if (reason is not null)
                {
                    summary = strings.GetString("MeshPreview.Message.Refused");
                }
                else if (nativeFailure is not null)
                {
                    summary = strings.GetString("MeshPreview.Message.NativeFailed");
                }
                else
                {
                    summary = strings.GetString("MeshPreview.Message.NoGeometry");
                }

                Add(lines, reason);
                Add(lines, error);
                Add(lines, nativeFailure is null ? null : NativeFailure(strings, nativeFailure));
                break;
            case Outcome.ViewerUnavailable:
                summary = strings.GetString(nativeFailure is not null ? "MeshPreview.Message.NativeFailed"
                    : "MeshPreview.Message.Refused");
                Add(lines, reason ?? (nativeFailure is null
                    ? strings.GetString("MeshPreview.Reason.NotOffered")
                    : null));
                Add(lines, nativeFailure is null ? null : NativeFailure(strings, nativeFailure));
                Add(lines, ViewerFailure(strings, viewerFailure, viewerRuntimeMissing));
                break;
            case Outcome.Failed:
                summary = strings.GetString("MeshPreview.Message.Failed");
                Add(lines, nativeFailure is null ? null : NativeFailure(strings, nativeFailure));
                Add(lines, error);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome,
                    "A drawn row has no message, and the outcome must be defined.");
        }

        return new ScenePreviewMessage(summary, Join(lines));
    }

    /// <summary>Gets the line that says why the compatibility viewer could not start.</summary>
    /// <param name="strings">The window's display-language catalog.</param>
    /// <param name="failure">The start's own failure message, or null when unknown.</param>
    /// <param name="runtimeMissing">Whether the computer has no WebView2 Runtime.</param>
    /// <returns>The missing runtime when it is missing, else the failure's message, else that the cause is unknown.</returns>
    private static string ViewerFailure(IStringCatalog strings, string? failure, bool runtimeMissing)
    {
        if (runtimeMissing)
        {
            return strings.GetString(RuntimeMissingKey);
        }

        return string.IsNullOrWhiteSpace(failure)
            ? strings.GetString(UnknownStartFailureKey)
            : strings.Format("MeshPreview.Reason.ViewerUnavailable", failure);
    }

    /// <summary>Adds a line that says something and is not already there.</summary>
    /// <param name="lines">The lines so far.</param>
    /// <param name="line">The line, or null.</param>
    private static void Add(List<string> lines, string? line)
    {
        if (!string.IsNullOrWhiteSpace(line) && !lines.Contains(line, StringComparer.Ordinal))
        {
            lines.Add(line);
        }
    }

    /// <summary>Joins the lines, or gives null when there are none.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The lines separated by line breaks, or null.</returns>
    private static string? Join(List<string> lines)
    {
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
