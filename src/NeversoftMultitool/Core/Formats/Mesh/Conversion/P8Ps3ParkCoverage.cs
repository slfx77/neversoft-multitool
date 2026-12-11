// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects texture coverage for the qualified terrain and decal shaders.</summary>
internal static class P8Ps3ParkCoverage
{
    internal static void Apply(ModelDocument document, CancellationToken token)
    {
        var candidates = FindCoverage(document, token);
        foreach (var mesh in document.Meshes)
        {
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                var index = primitive.MaterialIndex;
                if (primitive.Indices.Length == 0 || !candidates.TryGetValue(index, out var coverage))
                {
                    continue;
                }

                var material = document.Materials[index];
                material.AlphaMode = coverage.Mode;
                material.AlphaCutoff = coverage.Cutoff;
                material.BaseColor = coverage.Color;
                ProjectTextureCoverage(primitive.Vertices, token);
            }
        }
    }

    private static void ProjectTextureCoverage(Span<ModelVertex> vertices, CancellationToken token)
    {
        // Both shader variants use the tinted diffuse alpha. Keep original vertex channels in NativeSource.
        for (var i = 0; i < vertices.Length; i++)
        {
            if ((i & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var vertex = vertices[i];
            if (vertex.Color.W != 1f)
            {
                vertices[i] = vertex with { Color = vertex.Color with { W = 1f } };
            }
        }
    }

    private static Dictionary<int, Coverage> FindCoverage(ModelDocument document, CancellationToken token)
    {
        var candidates = new Dictionary<int, Coverage>();
        for (var index = 0; index < document.Materials.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var material = document.Materials[index];
            if (material.AlphaMode != ModelAlphaMode.Opaque ||
                material.TextureIndex is not { } image || (uint)image >= (uint)document.Textures.Count ||
                document.Textures[image] is not { NativeChecksum: { } bound, PngBytes.Length: > 0 })
            {
                continue;
            }
            if (GetDecal(material) is { } decal && bound == decal.Texture)
            {
                candidates.Add(index, new Coverage(decal.Mode, decal.Reference / 255f, decal.Color));
            }
            else if (GetCutoff(material, out var checksum) is { } cutoff && bound == checksum)
            {
                candidates.Add(index, new Coverage(ModelAlphaMode.Mask, cutoff, material.BaseColor));
            }
        }
        return candidates;
    }

    internal static float? MaskCutoff(RenderMaterial material)
    {
        if (material.AlphaMode != ModelAlphaMode.Mask)
        {
            return null;
        }

        var authored = GetDecal(material) is { Mode: ModelAlphaMode.Mask } decal && material.BaseColor == decal.Color
            ? decal.Reference / 255f
            : GetCutoff(material, out _);
        // Shared and glTF accept equality. Lower the game's GREATER test at the preview boundary.
        return authored == material.AlphaCutoff ? MathF.BitIncrement(material.AlphaCutoff) : null;
    }

    internal static float? BlendCutoff(RenderMaterial material) =>
        material.AlphaMode == ModelAlphaMode.Blend && GetDecal(material) is { Mode: ModelAlphaMode.Blend } decal &&
        material.BaseColor == decal.Color && material.AlphaCutoff == decal.Reference / 255f
            ? MathF.BitIncrement(material.AlphaCutoff) : null;

    private static (uint Texture, Vector4 Color, byte Reference, ModelAlphaMode Mode)? GetDecal(RenderMaterial material) =>
        material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata source] ? source.Decal : null;

    private static float? GetCutoff(RenderMaterial material, out uint diffuseChecksum)
    {
        diffuseChecksum = 0;
        if (material.BaseColor.W != 1f ||
            material.NativeMetadata is not [P8Ps3ParkMaterialRenderMetadata
            {
                Source:
                {
                    IsShortRecord: false, DiffuseUvSet: 0, DiffuseUvScale: 1f,
                    SamplerRoles: ["m_sampPass0Diffuse", "m_sampAmbientMap", "m_sampShadowMap"]
                },
                Shader:
                {
                    ShaderChecksum: 0x961C0A84, DiffuseTextureIndex: 0,
                    TextureChecksums: [var checksum, _, _],
                    PixelProperties: [{ W: 1f }],
                    RenderState: [8, 5, 0, 0, 0, var packed, 0, 0, 0, 0, 0, 0]
                }
            }] || (packed & 0x00FFFFFF) != 0x00020000 || packed >> 24 == 0 || checksum == 0)
        {
            return null;
        }

        diffuseChecksum = checksum;
        return (packed >> 24) / 255f;
    }

    private readonly record struct Coverage(ModelAlphaMode Mode, float Cutoff, Vector4 Color);
}
