// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>Step 7 rules of the Files 3D preview: one wireframe control per viewer (B4) and the capture reasons (Q7).</summary>
public sealed class FilesModelViewingTests
{
    [Fact]
    public void ViewerFollowsWhatThePreviewPublished()
    {
        Assert.Equal(FilesModelViewer.None, FilesModelViewing.Of(false, false, false));
        Assert.Equal(FilesModelViewer.Scene, FilesModelViewing.Of(true, true, false));
        Assert.Equal(FilesModelViewer.World, FilesModelViewing.Of(true, false, true));
        Assert.Equal(FilesModelViewer.Web, FilesModelViewing.Of(true, false, false));
    }

    /// <summary>B4: the native view keeps its own toggle; every other viewer that draws something gets the Files toggle.</summary>
    [Fact]
    public void EachViewerShowsOneWireframeControl()
    {
        Assert.False(FilesModelViewing.ShowsFilesWireframe(FilesModelViewer.None));
        Assert.False(FilesModelViewing.ShowsFilesWireframe(FilesModelViewer.Scene));
        Assert.True(FilesModelViewing.ShowsFilesWireframe(FilesModelViewer.World));
        Assert.True(FilesModelViewing.ShowsFilesWireframe(FilesModelViewer.Web));
    }

    /// <summary>The native camera commands show for the native view, and stay while the next file is read.</summary>
    [Fact]
    public void SceneCameraShowsOnlyWhereItMovesTheView()
    {
        Assert.True(FilesModelViewing.ShowsSceneCamera(FilesModelViewer.None));
        Assert.True(FilesModelViewing.ShowsSceneCamera(FilesModelViewer.Scene));
        Assert.False(FilesModelViewing.ShowsSceneCamera(FilesModelViewer.World));
        Assert.False(FilesModelViewing.ShowsSceneCamera(FilesModelViewer.Web));
    }

    /// <summary>Q7: only the native view captures; the others state why, in the catalogue's words.</summary>
    [Fact]
    public void CaptureReasonsNameTheViewer()
    {
        Assert.Null(FilesModelViewing.CaptureUnavailableKey(FilesModelViewer.None));
        Assert.Null(FilesModelViewing.CaptureUnavailableKey(FilesModelViewer.Scene));
        Assert.Equal(FilesModelViewing.WebCaptureUnavailableKey,
            FilesModelViewing.CaptureUnavailableKey(FilesModelViewer.Web));
        Assert.Equal(FilesModelViewing.WorldCaptureUnavailableKey,
            FilesModelViewing.CaptureUnavailableKey(FilesModelViewer.World));
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        string[] keys = [FilesModelViewing.WebCaptureUnavailableKey, FilesModelViewing.WorldCaptureUnavailableKey];
        foreach (var key in keys)
        {
            Assert.NotEqual(key, english.GetString(key));
        }
    }

    /// <summary>The worldzone renderer draws no wireframe, so only a level it drew is shown again when the setting changes.</summary>
    [Fact]
    public void OnlyTheWorldzoneRendererShowsTheLevelAgain()
    {
        Assert.True(FilesModelViewing.IsWorldzoneRoute(FilesModelViewer.World, false, false));
        Assert.False(FilesModelViewing.IsWorldzoneRoute(FilesModelViewer.World, true, false));
        Assert.False(FilesModelViewing.IsWorldzoneRoute(FilesModelViewer.World, false, true));
        Assert.False(FilesModelViewing.IsWorldzoneRoute(FilesModelViewer.Scene, false, false));
        Assert.False(FilesModelViewing.IsWorldzoneRoute(FilesModelViewer.Web, false, false));
        Assert.True(FilesModelViewing.ReloadsForWireframe(true, true));
        Assert.False(FilesModelViewing.ReloadsForWireframe(true, false));
        Assert.False(FilesModelViewing.ReloadsForWireframe(false, true));
    }
}
