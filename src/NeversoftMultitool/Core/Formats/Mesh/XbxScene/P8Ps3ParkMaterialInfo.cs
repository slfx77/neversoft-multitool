// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Detached source bytes and named Cg sampler bindings in source texture order.</summary>
public sealed record P8Ps3ParkMaterialInfo(
    ReadOnlyMemory<byte> Record,
    ReadOnlyMemory<byte> PropertyBlock,
    IReadOnlyList<string> SamplerRoles,
    bool IsShortRecord,
    int? DiffuseUvSet = null,
    float DiffuseUvScale = 1f);
