// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>A scene of a park editor and its textures, as the game stores them.</summary>
/// <param name="Scene">The scene.</param>
/// <param name="Textures">Its textures.</param>
/// <param name="IsPackaged">Whether they are of the kind American Wasteland keeps in packages.</param>
internal sealed record ThugParkScenery(byte[] Scene, byte[] Textures, bool IsPackaged)
{
    /// <summary>Reads the scene.</summary>
    internal Ps2GeomLayer ToLayer() => IsPackaged ? Ps2GeomLayer.ReadPackaged(Scene, Textures) : Ps2GeomLayer.Read(Scene, Textures);
}
