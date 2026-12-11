// SPDX-License-Identifier: 0BSD
using System.Numerics;
using static NeversoftMultitool.Core.Formats.Mesh.XbxScene.NextGenSceneBinary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the shared POSITION1 pivot declared by Bell's original ScreenAligned draw.</summary>
internal static class ProvingGroundBellBillboardDraw
{
    internal const uint Material = 0x8CFD130F;
    internal const uint Shader = 0x605717BF;
    internal const uint DiffuseTexture = 0x67DADFAE;
    internal const uint MaskTexture = 0xE7A5C290;

    internal static void ValidateMaterial(XbxMaterial? material)
    {
        if (material?.NextGenPs3 is not { ShaderChecksum: Shader, DiffuseTextureIndex: 0, ProvingGroundAlphaReference: 0 } state ||
            state.TextureChecksums is not [DiffuseTexture, MaskTexture] ||
            state.RenderState is not [0, 0, 0, 0, 3, 0])
        {
            throw new InvalidDataException("The selected Bell material lacks the original ScreenAligned inputs.");
        }
    }

    internal static void ValidateXenMaterial(XbxMaterial? material)
    {
        if (material is not
            {
                ProvingGroundDiffuseUv: 0,
                ProvingGroundDiffuseTiling: 1f,
                NextGenXen:
                {
                    ShaderChecksum: Shader,
                    DiffuseTextureIndex: 0,
                    ProvingGroundAlphaReference: 0,
                    TextureChecksums: [DiffuseTexture, MaskTexture],
                    RenderState: [0, 0, 0, 0, 3, 0],
                    PixelProperties: [{ W: 1f }, { X: 1f, Y: 1f, Z: 1f, W: 1f }],
                    VertexProperties:
                    [
                        var c0, var c1, var c2, var c3, var c4,
                        { X: 0.15f, Y: 0f, Z: 0f, W: 0f }, { X: 13f, Y: 0f, Z: 0f, W: 0f },
                        var c7, var c8, var c9, var c10
                    ]
                }
            } || c0 != Vector4.Zero || c1 != Vector4.Zero || c2 != Vector4.Zero || c3 != Vector4.Zero ||
            c4 != Vector4.Zero || c7 != Vector4.Zero || c8 != Vector4.Zero || c9 != Vector4.Zero || c10 != Vector4.Zero)
        {
            throw new InvalidDataException("The selected Xbox 360 Bell material lacks the original ScreenAligned inputs.");
        }
    }

    internal static Vector3 ReadPivot(byte[] vram, int start, int stride, ushort uvMask, XbxVertex[] vertices,
        ushort[] indices, bool xen = false)
    {
        if (stride != 40 || uvMask != (xen ? 10 : 5) || vertices.Length != 4 || indices.Length != 6 || indices.Distinct().Count() != 4 ||
            vertices.Select(vertex => vertex.Position).Distinct().Count() != 4)
        {
            throw new InvalidDataException("The selected Bell billboard lacks its original four-corner vertex declaration.");
        }

        var pivot = ReadVec3(vram, start + 12);
        if (!float.IsFinite(pivot.X) || !float.IsFinite(pivot.Y) || !float.IsFinite(pivot.Z))
        {
            throw new InvalidDataException("The Bell billboard pivot is not finite.");
        }
        for (var corner = 1; corner < vertices.Length; corner++)
        {
            if (ReadVec3(vram, start + corner * stride + 12) != pivot)
            {
                throw new InvalidDataException("The Bell billboard corners do not share one pivot.");
            }
        }
        return pivot;
    }
}
