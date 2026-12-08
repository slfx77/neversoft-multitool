// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>
///     Frames the tile of a still PlayStation figure on its face and upper shoulders, like the character tiles of
///     every application.
/// </summary>
/// <remarks>
///     The crop is the shared head rule's (<see cref="PortraitHeadNode" />), measured from the figure's head part
///     (<see cref="PsxFigureHead" />) with everything the file attaches to it, and framed by the shared tile style. A
///     figure whose file names its hips but no head, such as Mysterio, is framed from the head the shared rule finds:
///     the top of his chest above his arms, with the bowl. A figure whose file names a head part the import leaves out,
///     or names neither head nor hips, keeps its whole-figure tile. Model pictures (PNG) show the whole figure.
/// </remarks>
internal sealed class PsxFigurePortrait
{
    private readonly PsxFigureHead? _head;

    /// <summary>Finds the head parts of a prepared still figure.</summary>
    /// <param name="prepared">The prepared figure (<see cref="MeshPreviewResult.HasPsxFigure" />).</param>
    internal PsxFigurePortrait(MeshPreviewResult prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        _head = prepared.SourceDocument?.NativeSource is PsxNativeSource native ? PsxFigureHead.Find(native) : null;
        RestFront = prepared.FacesPositiveZ ? Vector3.UnitZ : -Vector3.UnitZ;
    }

    /// <summary>
    ///     The head parts the tile can be cropped to, as mesh indices in file order; empty for a whole-figure tile.
    ///     They are known from the prepared model, before any capture.
    /// </summary>
    internal IReadOnlyList<int> HeadParts => _head?.Parts ?? [];

    /// <summary>
    ///     Whether the tile is cropped to a head the shared rule finds, for a figure that names its hips but no head
    ///     (<see cref="PsxFigureHead.FindsHead" />). It is known from the prepared model, before any capture.
    /// </summary>
    internal bool FindsHead => _head?.FindsHead ?? false;

    /// <summary>
    ///     The figure's front in the stored pose: the front the tile's whole-figure frame takes for the same model.
    /// </summary>
    internal Vector3 RestFront { get; }

    /// <summary>Frames the posed figure's face and upper shoulders.</summary>
    /// <param name="pose">The published pose of the figure's still scene.</param>
    /// <param name="bounds">The bounds of the whole posed figure.</param>
    /// <param name="aspect">The tile's width divided by its height.</param>
    /// <param name="frame">The tile's camera; null when the tile keeps the whole figure.</param>
    /// <param name="token">Cancels the measurement.</param>
    /// <returns>
    ///     False when no drawn head part or found head measures (<see cref="PsxFigureHead.TryMeasure" />) or the crop
    ///     cannot be represented by the camera; the tile then shows the whole figure.
    /// </returns>
    internal bool TryFrame(ScenePoseWorkspace pose, Bounds3 bounds, float aspect,
        [NotNullWhen(true)] out CameraFrame? frame, CancellationToken token)
    {
        frame = null;
        if (_head is null || !_head.TryMeasure(pose, RestFront, aspect, out var region, out var facing, token))
        {
            return false;
        }

        try
        {
            frame = NativeSceneThumbnailStyle.Frame(NativeSceneThumbnailSubject.Character, bounds, facing,
                Vector3.UnitY, aspect, region);
        }
        catch (ArithmeticException)
        {
            // The camera's Float32 transform cannot hold this crop.
            return false;
        }

        return true;
    }
}
