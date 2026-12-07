// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     What the game expands one sprite corner from: the two positions that set its axis on screen and its signed
///     half-width, in the basis and units of the emitted positions (glTF basis, model units).
/// </summary>
/// <param name="Anchor">The position the corner is placed beside; the corner is drawn at this position's depth.</param>
/// <param name="Mate">The position that sets the on-screen axis together with the anchor.</param>
/// <param name="HalfWidth">
///     The signed distance from the anchor, across the axis, as the vertex stores it. Its sign is not turned with the
///     basis: the corner rule of <see cref="PsxSpriteCornerProjection" /> takes it as stored.
/// </param>
internal readonly record struct PsxSpriteCornerSource(Vector3 Anchor, Vector3 Mate, float HalfWidth);
