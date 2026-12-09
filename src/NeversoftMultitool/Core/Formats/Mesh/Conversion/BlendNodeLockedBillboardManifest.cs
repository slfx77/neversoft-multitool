// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A bone that turns about one of its own axes toward the camera, as written into the Blender package: the importer
///     gives the pose bone a Locked Track constraint on the scene camera.
/// </summary>
internal sealed class BlendNodeLockedBillboardManifest
{
    /// <summary>The bone-local axis the bone turns about, one of the bone's own axes.</summary>
    public required float[] Axis { get; init; }

    /// <summary>The bone-local front the turn aims at the camera, one of the bone's own axes.</summary>
    public required float[] Front { get; init; }

    /// <summary>The aim: <c>CameraPosition</c>, from the bone's origin to the camera's position.</summary>
    public required string Aim { get; init; }
}
