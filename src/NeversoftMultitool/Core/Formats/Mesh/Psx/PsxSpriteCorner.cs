// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>One sprite corner of a <see cref="PsxSpriteCornerLayout" />.</summary>
/// <param name="VertexIndex">The corner's index in the mesh's vertices.</param>
/// <param name="AnchorIndex">
///     The vertex whose projection the corner is placed beside: raw X, a byte offset into the mesh's projected array,
///     divided by 8.
/// </param>
/// <param name="MateIndex">The vertex that sets the on-screen axis with the anchor: raw Y divided by 8.</param>
/// <param name="HalfWidth">
///     The signed half-width as stored (raw Z, which the sprite handler loads as IR0), in the units of the mesh's raw
///     positions. The corner vertex's <see cref="PsxVertex.Z" /> holds the same value in model units.
/// </param>
internal readonly record struct PsxSpriteCorner(int VertexIndex, int AnchorIndex, int MateIndex, short HalfWidth);
