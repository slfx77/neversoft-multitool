// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>Which viewer of the Files 3D preview draws the shown model or level.</summary>
internal enum FilesModelViewer
{
    /// <summary>Nothing is drawn yet, or nothing at all: a model is being read, or none is shown.</summary>
    None,

    /// <summary>The native scene view, whose own wireframe toggle and Overlays button lie on its picture.</summary>
    Scene,

    /// <summary>A level viewer: the world view of a placed DDM or the PS2 worldzone renderer.</summary>
    World,

    /// <summary>The web viewer, which shows what the native viewers do not read.</summary>
    Web
}

/// <summary>
///     The rules of the Files 3D preview that do not need a window: which wireframe control a viewer shows, why Save
///     image is not available, and when a change of wireframe must show the level again. The native scene view has
///     the wireframe toggle of its own command panel on its picture; every other viewer gets the Files toggle at the
///     same place, so each viewer has exactly one (review B4). Both toggles drive one setting.
/// </summary>
internal static class FilesModelViewing
{
    /// <summary>The reason shown in the Render pane while the web viewer draws the model.</summary>
    public const string WebCaptureUnavailableKey = "Files.Render.Unavailable.Web";

    /// <summary>The reason shown in the Render pane while a level viewer draws the level.</summary>
    public const string WorldCaptureUnavailableKey = "Files.Render.Unavailable.World";

    /// <summary>The viewer that draws a published preview.</summary>
    /// <param name="published">Whether the preview controller published a picture for the shown file.</param>
    /// <param name="nativeMesh">Whether the native scene view shows it.</param>
    /// <param name="world">Whether a level viewer shows it.</param>
    /// <returns>The viewer; None while nothing is published.</returns>
    public static FilesModelViewer Of(bool published, bool nativeMesh, bool world)
    {
        if (nativeMesh)
        {
            return FilesModelViewer.Scene;
        }

        if (world)
        {
            return FilesModelViewer.World;
        }

        return published ? FilesModelViewer.Web : FilesModelViewer.None;
    }

    /// <summary>
    ///     Whether the Files wireframe toggle lies on the picture. It does for the level viewers and the web viewer,
    ///     which have none of their own; the native scene view shows its own toggle there instead.
    /// </summary>
    /// <param name="viewer">The viewer that draws the preview.</param>
    /// <returns>True for the level viewers and the web viewer.</returns>
    public static bool ShowsFilesWireframe(FilesModelViewer viewer) =>
        viewer is FilesModelViewer.World or FilesModelViewer.Web;

    /// <summary>
    ///     Whether the Render tab shows the native view's camera commands: not while a level viewer or the web viewer
    ///     draws, since they move the native view only (the level viewers' own camera settings are in the Display tab),
    ///     but while a file is being read, so the tab does not change between two models.
    /// </summary>
    /// <param name="viewer">The viewer that draws the preview.</param>
    /// <returns>True for the native view and while nothing is drawn.</returns>
    public static bool ShowsSceneCamera(FilesModelViewer viewer) =>
        viewer is FilesModelViewer.None or FilesModelViewer.Scene;

    /// <summary>
    ///     The catalogue key of the reason Save image is not available, or null when the viewer captures (the native
    ///     scene view) or nothing is shown. Only the native scene view captures its picture today (owner question Q7).
    /// </summary>
    /// <param name="viewer">The viewer that draws the preview.</param>
    /// <returns>The reason's key, or null.</returns>
    public static string? CaptureUnavailableKey(FilesModelViewer viewer) => viewer switch
    {
        FilesModelViewer.Web => WebCaptureUnavailableKey,
        FilesModelViewer.World => WorldCaptureUnavailableKey,
        _ => null
    };

    /// <summary>
    ///     Whether a published preview shows the file in the PS2 worldzone renderer. That renderer draws no wireframe,
    ///     so the preview controller sends a PS2 level there only while wireframe is off; a level viewer that shows a
    ///     file other than a placed DDM level (which the world view draws, wireframe included) is that renderer.
    /// </summary>
    /// <param name="viewer">The viewer that draws the preview.</param>
    /// <param name="placedLevel">Whether the file is a placed DDM level.</param>
    /// <param name="wireframe">The wireframe setting the preview was prepared with.</param>
    /// <returns>True when the worldzone renderer draws the file.</returns>
    public static bool IsWorldzoneRoute(FilesModelViewer viewer, bool placedLevel, bool wireframe) =>
        viewer == FilesModelViewer.World && !placedLevel && !wireframe;

    /// <summary>
    ///     Whether a change of the wireframe setting must prepare the shown file again: only a file the worldzone
    ///     renderer drew, which moves to a viewer that draws wireframe when it is turned on and back when it is
    ///     turned off. Every other viewer applies the setting at once, and a file first shown with wireframe on keeps
    ///     its viewer until it is selected again.
    /// </summary>
    /// <param name="worldzoneRoute">Whether the worldzone renderer drew the shown file (<see cref="IsWorldzoneRoute" />).</param>
    /// <param name="changed">Whether the setting changed value.</param>
    /// <returns>True when the file must be shown again.</returns>
    public static bool ReloadsForWireframe(bool worldzoneRoute, bool changed) => worldzoneRoute && changed;
}
