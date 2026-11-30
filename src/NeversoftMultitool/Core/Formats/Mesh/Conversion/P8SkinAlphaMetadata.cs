// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The default Project 8 SkinShader uses its top-sampler alpha for coverage.</summary>
internal sealed record P8SkinAlphaMetadata(XbxNativeSkinProfile Profile, uint Checksum, uint Flags, uint BlendMode,
    byte CutoffByte, float OriginalDiffuseAlpha) : NativeRenderMetadata(
        Profile == XbxNativeSkinProfile.LaterXen ? "p8_xen_skin_alpha" : "p8_ps3_skin_alpha")
{
    internal bool AlphaTestEnabled => (Flags & 0x40) == 0;

    internal static void Apply(ModelDocument document, RenderMaterial material, XbxMaterial source)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsP8Ps3Park: false, IsProvingGroundPs3Park: false } native
            || source.P8Ps3Park is not null || material.TextureIndex is null
            || source.Passes is not [{ HasColor: true } pass] || pass.TextureChecksum == 0)
        {
            return;
        }

        IReadOnlyList<uint> state;
        IReadOnlyList<uint> textures;
        int referenceWord;
        var profile = native.Scene.NativeSkinProfile;
        switch (profile)
        {
            case XbxNativeSkinProfile.LaterPs3 when source.NextGenPs3 is { ShaderChecksum: 0x852105C8, DiffuseTextureIndex: 1 } ps3:
                state = ps3.RenderState;
                textures = ps3.TextureChecksums;
                referenceWord = 5;
                break;
            case XbxNativeSkinProfile.LaterXen when source.NextGenXen is { ShaderChecksum: 0x852105C8, DiffuseTextureIndex: 1 } xen:
                state = xen.RenderState;
                textures = xen.TextureChecksums;
                // The 360 inserts a word ahead of the packed alpha reference (+0x38 instead of +0x34).
                referenceWord = 6;
                break;
            default:
                return;
        }

        if (state.Count != 12 || state[0] != 1 || state[4] is not (0 or 3)
            || textures.Count < 2 || textures[1] != pass.TextureChecksum)
        {
            return;
        }

        // Submit_State enables GEQUAL when flag 0x40 is clear; blend 3 uses source alpha.
        var alpha = new P8SkinAlphaMetadata(profile, source.Checksum, state[1], state[4],
            (byte)(state[referenceWord] >> 24), pass.ColorW);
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
