// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The render state one PSX level material stands for: the texture it binds and the face's blend and culling state.</summary>
/// <param name="TextureId">
///     The texture checksum the material binds, or null when it binds none. Checksum 0 is an ordinary identifier:
///     the engine's texture table keys on the full 32-bit checksum and has no reserved value.
/// </param>
/// <param name="SemiTransparent">Whether the face blends with the background.</param>
/// <param name="DoubleSided">Whether the face is drawn from both sides.</param>
/// <param name="BlendRate">The face's PlayStation blend equation, 0 to 3.</param>
internal readonly record struct PsxMaterialKey(uint? TextureId, bool SemiTransparent, bool DoubleSided, int BlendRate);
