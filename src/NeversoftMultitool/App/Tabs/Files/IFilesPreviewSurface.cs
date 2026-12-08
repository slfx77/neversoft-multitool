// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>
///     One media surface of the Files preview: the picture (<see cref="FilesImageSurface" />, step 5), the 3D view
///     (step 7) or the player (steps 8 and 9). <see cref="FilesPreviewHost.AddSurface" /> registers it; the host then
///     routes a selected node to it through <see cref="FilesPreviewRouting" />, shows exactly one surface, and
///     retires a surface before it shows another.
/// </summary>
/// <remarks>
///     Every member runs on the UI thread. The host runs one request at a time: <see cref="ShowAsync" /> of a newer
///     selection starts only after the older one returned, so it must return promptly once its token is canceled.
/// </remarks>
internal interface IFilesPreviewSurface
{
    /// <summary>Which route this surface serves: Image, Model or Media. One surface per route.</summary>
    FilesPreviewSurface Kind { get; }

    /// <summary>The element the host shows and hides; collapsed in XAML until the host shows it.</summary>
    UIElement Element { get; }

    /// <summary>
    ///     Whether this surface can show a node. When it cannot, the host falls through to the next surface the
    ///     node's media has (a PSX without a 3D view shows its first texture), then to Contents.
    /// </summary>
    /// <param name="node">The selected node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>True when <see cref="ShowAsync" /> can show the node.</returns>
    bool CanShow(BrowseNode node, BrowseTree tree);

    /// <summary>Shows a node on this surface, which the host has made visible.</summary>
    /// <param name="node">The selected node, which <see cref="CanShow" /> accepted.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="token">
    ///     Live while the node is shown; canceled by the next selection, by a clear and by disposal. Slow work goes
    ///     to a worker and observes it. The surface keeps the node readable itself
    ///     (<see cref="BrowseAssetSources.AcquireLease" />) for as long as it reads it.
    /// </param>
    /// <returns>Completion after the node is shown or the token was canceled. A failure is reported by the host.</returns>
    Task ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token);

    /// <summary>
    ///     Retires what is shown before the host hides this surface for another one, clears the preview, or is
    ///     disposed: playback stops, native resources and leases are released.
    /// </summary>
    /// <returns>Completion after everything of the shown node was released.</returns>
    ValueTask ClearAsync();
}
