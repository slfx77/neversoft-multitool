// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>Applies the verified unfaded draw state of the three retail Spider-Man alternate outfits.</summary>
internal static class N64Thps2StaticCoverage
{
    private const int OutfitTextureSlot = 1239;
    private const ushort OutfitGroupKind = 0x7001;
    private const ushort LegacyBlendFace = 0x09CF;

    internal static IReadOnlyList<N64RenderBankFile.N64RenderMesh> Apply(
        N64ModelNativeSource source, IReadOnlyList<N64RenderBankFile.N64RenderMesh> meshes)
    {
        if (!source.UsesRetailThps2DrawState || source.RenderBankId is not (>= 65 and <= 67) ||
            source.TextureProvider(OutfitTextureSlot) is not
                { UsesCi4TextureCoverage: true, HasCutout: true, HasGraduatedAlpha: false })
        {
            return meshes;
        }

        return meshes.Select(mesh => Apply(mesh)).ToArray();
    }

    private static N64RenderBankFile.N64RenderMesh Apply(N64RenderBankFile.N64RenderMesh mesh)
    {
        if (!mesh.Triangles.Any(IsLegacyBlendFace))
        {
            return mesh;
        }

        // The cartridge submits this display list under one RDP coverage state. Blob B's PS1
        // rate bits survive in the source data but must not split or lift its N64 geometry.
        return mesh with
        {
            Triangles = mesh.Triangles.Select(triangle => IsLegacyBlendFace(triangle)
                ? triangle with { UsesTextureCoverage = true }
                : triangle).ToArray()
        };
    }

    private static bool IsLegacyBlendFace(N64RenderBankFile.N64Triangle triangle) =>
        triangle.GroupKind == OutfitGroupKind && triangle.TextureSlot == OutfitTextureSlot &&
        triangle.FaceFlags == LegacyBlendFace;
}
