// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The PS3 SkinShader default technique writes its top-sampler alpha unchanged to the framebuffer.</summary>
internal sealed record P8Ps3SkinAlphaMetadata(uint Checksum, uint Flags, uint BlendMode, byte CutoffByte,
    float OriginalDiffuseAlpha) : NativeRenderMetadata("p8_ps3_skin_alpha")
{
    internal bool AlphaTestEnabled => (Flags & 0x40) == 0;

    internal static void Apply(ModelDocument document, RenderMaterial material, XbxMaterial source)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: false, Scene.NativeSkinProfile: XbxNativeSkinProfile.LaterPs3 }
            || source.P8Ps3Park is not null || material.TextureIndex is null
            || source.NextGenPs3 is not { ShaderChecksum: 0x852105C8, DiffuseTextureIndex: 1 } shader
            || shader.RenderState.Count != 12 || shader.RenderState[0] != 1 || shader.RenderState[4] is not (0 or 3)
            || shader.TextureChecksums.Count < 2 || source.Passes is not [{ HasColor: true } pass]
            || pass.TextureChecksum == 0 || pass.TextureChecksum != shader.TextureChecksums[1])
        {
            return;
        }
        // Aug 31 PS3 CMaterialInstance::Submit_State (+0x24 flags, +0x30 blend, +0x34 reference)
        // submits GEQUAL. SetBlendMode(3) adds src * srcAlpha + dst * (1 - srcAlpha) for RGB.
        var alpha = new P8Ps3SkinAlphaMetadata(source.Checksum, shader.RenderState[1], shader.RenderState[4],
            (byte)(shader.RenderState[5] >> 24), pass.ColorW);
        material.BaseColor = new(pass.Color, 1f);
        if (alpha.AlphaTestEnabled)
        {
            material.AlphaCutoff = alpha.CutoffByte / 255f;
        }
        material.AlphaMode = alpha.BlendMode switch
        {
            3 => ModelAlphaMode.Blend,
            _ when alpha.AlphaTestEnabled && alpha.CutoffByte > 0 => ModelAlphaMode.Mask,
            _ => ModelAlphaMode.Opaque
        };
        material.NativeMetadata.Add(alpha);
    }

    internal Dictionary<string, object?> ToDictionary()
    {
        return new Dictionary<string, object?>
        {
            ["kind"] = Kind,
            ["checksum"] = Checksum,
            ["flags"] = Flags,
            ["blendMode"] = BlendMode,
            ["cutoffByte"] = CutoffByte,
            ["originalDiffuseAlpha"] = OriginalDiffuseAlpha,
            ["alphaTestEnabled"] = AlphaTestEnabled
        };
    }
}
