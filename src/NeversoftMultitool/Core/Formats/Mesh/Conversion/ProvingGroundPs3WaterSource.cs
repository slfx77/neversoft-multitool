// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Native resources of this exact material on the owning model document.</summary>
internal sealed record ProvingGroundPs3WaterSource(uint MaterialChecksum, ProvingGroundPs3WaterInputs Inputs,
    Ps3Bc1Cubemap? Cube, MeshChecksumTextureResolver? Textures);
