// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Project 8 SkinShader and Proving Ground HairShader coverage inputs.</summary>
internal sealed record NextGenSkinAlphaMetadata(XbxNativeSkinProfile Profile, uint Checksum, uint Flags, uint BlendMode,
    byte CutoffByte, float OriginalDiffuseAlpha) : NativeRenderMetadata(
        Profile switch
        {
            XbxNativeSkinProfile.LaterPs3 => "p8_ps3_skin_alpha",
            XbxNativeSkinProfile.LaterXen => "p8_xen_skin_alpha",
            XbxNativeSkinProfile.ProvingGroundPs3 => "pg_ps3_hair_alpha",
            _ => throw new ArgumentOutOfRangeException(nameof(Profile))
        })
{
    internal bool AlphaTestEnabled => (Flags & 0x40) == 0;
    // The stock preview and glTF MASK compare inclusively. Advance by one float to preserve RSX GREATER.
    internal float? ProvingGroundPreviewCutoff =>
        Profile == XbxNativeSkinProfile.ProvingGroundPs3 && AlphaTestEnabled && CutoffByte is > 0 and < 255
            ? MathF.BitIncrement(CutoffByte / 255f)
            : null;

    internal string GltfExtrasKey => Profile switch
    {
        XbxNativeSkinProfile.LaterPs3 => "neversoftP8Ps3SkinAlpha",
        XbxNativeSkinProfile.LaterXen => "neversoftP8XenSkinAlpha",
        XbxNativeSkinProfile.ProvingGroundPs3 => "neversoftPgPs3HairAlpha",
        _ => throw new ArgumentOutOfRangeException(nameof(Profile))
    };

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
        byte cutoff;
        var profile = native.Scene.NativeSkinProfile;
        switch (profile)
        {
            case XbxNativeSkinProfile.LaterPs3 when source.NextGenPs3 is { ShaderChecksum: 0x852105C8, DiffuseTextureIndex: 1 } ps3:
                state = ps3.RenderState;
                textures = ps3.TextureChecksums;
                if (state.Count != 12 || state[0] != 1) return;
                cutoff = (byte)(state[5] >> 24);
                break;
            case XbxNativeSkinProfile.LaterXen when source.NextGenXen is { ShaderChecksum: 0x852105C8, DiffuseTextureIndex: 1 } xen:
                state = xen.RenderState;
                textures = xen.TextureChecksums;
                // The 360 inserts a word ahead of the packed alpha reference (+0x38 instead of +0x34).
                if (state.Count != 12 || state[0] != 1) return;
                cutoff = (byte)(state[6] >> 24);
                break;
            case XbxNativeSkinProfile.ProvingGroundPs3 when source.NextGenPs3 is
                { ShaderChecksum: 0x6F3F03F3, DiffuseTextureIndex: 1, ProvingGroundAlphaReference: { } reference } hair:
                state = hair.RenderState;
                textures = hair.TextureChecksums;
                if (state.Count != 6 || state[0] != 0) return;
                cutoff = reference;
                break;
            default:
                return;
        }

        if (state[4] is not (0 or 3)
            || textures.Count < 2 || textures[1] != pass.TextureChecksum)
        {
            return;
        }

        // v4 keeps flags at +CC and blend mode at +D8. Its original HairShader RSX
        // fragments at 0x1CB948 and 0x1CEB28 output m_sampDiffuse.a * m_psDiffuseColor.a.
        var alpha = new NextGenSkinAlphaMetadata(profile, source.Checksum, state[1], state[4], cutoff, pass.ColorW);
        var isPgHair = profile == XbxNativeSkinProfile.ProvingGroundPs3;
        material.BaseColor = new(pass.Color, isPgHair ? pass.ColorW : 1f);
        if (isPgHair) material.DoubleSided = (alpha.Flags & 8) != 0;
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
        var result = new Dictionary<string, object?>
        {
            ["kind"] = Kind,
            ["checksum"] = Checksum,
            ["flags"] = Flags,
            ["blendMode"] = BlendMode,
            ["cutoffByte"] = CutoffByte,
            ["originalDiffuseAlpha"] = OriginalDiffuseAlpha,
            ["alphaTestEnabled"] = AlphaTestEnabled
        };
        if (Profile == XbxNativeSkinProfile.ProvingGroundPs3)
        {
            result["alphaComparison"] = AlphaTestEnabled ? "greater" : "disabled";
            result["depthCompare"] = (Flags & 0x10) == 0 ? "less_equal" : "always";
            result["depthWrite"] = (Flags & 0x20) == 0;
        }
        return result;
    }
}
