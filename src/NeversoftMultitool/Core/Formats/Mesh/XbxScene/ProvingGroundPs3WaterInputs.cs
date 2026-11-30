// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Authored inputs to the interactive WaterCubeRefraction template in the PS3 Proving Ground material library.</summary>
internal sealed class ProvingGroundPs3WaterInputs
{
    internal readonly record struct Sampler(uint Checksum, int TextureUnit);

    private readonly NextGenPs3MaterialInfo _material;

    private ProvingGroundPs3WaterInputs(NextGenPs3MaterialInfo material) => _material = material;

    internal static ProvingGroundPs3WaterInputs? From(NextGenPs3MaterialInfo? material) =>
        material is { ShaderChecksum: 0x2858C985, TextureChecksums.Count: 4, VertexProperties.Count: 2,
            PixelProperties.Count: 13, ProvingGroundAlphaReference: not null } &&
        material.VertexProperties.All(IsFinite) && material.PixelProperties.All(IsFinite) ? new(material) : null;

    private static bool IsFinite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);

    // Original property order differs from the Cg program's texture units: 1, 2, 0, 3.
    // Unit 12 is populated at runtime; no fifth texture property exists in the material.
    internal Sampler WaterNormal => new(_material.TextureChecksums[0], 1);
    internal Sampler NoisyNormal => new(_material.TextureChecksums[1], 2);
    internal Sampler LerpMap => new(_material.TextureChecksums[2], 0);
    internal Sampler EnvironmentCube => new(_material.TextureChecksums[3], 3);
    internal Vector4 Velocity1 => _material.VertexProperties[0];
    internal Vector4 Velocity2 => _material.VertexProperties[1];
    internal float SpecularPower => _material.PixelProperties[0].X;
    internal float WaterAlpha => _material.PixelProperties[1].X;
    internal Vector4 WaterColor0 => _material.PixelProperties[2];
    internal Vector4 WaterColor1 => _material.PixelProperties[3];
    internal Vector4 SpecularColor => _material.PixelProperties[4];
    internal float NormalBumpiness1 => _material.PixelProperties[5].X;
    internal float NormalBumpiness2 => _material.PixelProperties[6].X;
    internal float NormalOffsetScale => _material.PixelProperties[7].X;
    internal float EnvironmentIntensity => _material.PixelProperties[8].X;
    internal float FresnelAmount => _material.PixelProperties[9].X;
    internal float FresnelPower => _material.PixelProperties[10].X;
    internal float IndexOfRefraction => _material.PixelProperties[11].X;
    internal float ProceduralNormalBumpiness => _material.PixelProperties[12].X;
}
