// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Owned texture readers for the selected Project 8 PS3 dictionary and VRAM resources.</summary>
internal sealed record P8Ps3ParkTextureBank(
    MeshChecksumTextureResolver Diffuse, IReadOnlyDictionary<uint, Ps3BcMipChain> MipChains);
