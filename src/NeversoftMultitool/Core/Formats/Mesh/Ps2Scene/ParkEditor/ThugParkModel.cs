// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>A park built into a level.</summary>
/// <param name="Document">The level: sky, park and surroundings.</param>
/// <param name="Layout">Where the park's parts went.</param>
/// <param name="Rails">How many pieces of rail the player's rails have.</param>
/// <param name="Posts">How many posts stand under them.</param>
internal sealed record ThugParkModel(ModelDocument Document, ThugParkLayout Layout, int Rails, int Posts);
