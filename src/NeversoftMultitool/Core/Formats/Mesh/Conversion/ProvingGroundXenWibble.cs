// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The supplied-time diffuse scroll and coverage of the four retail Bedroom Wibble materials.</summary>
internal sealed record ProvingGroundXenWibble(uint Checksum, float VelocityV, byte Reference, float SpecularPower,
    bool ClampV)
    : NativeRenderMetadata("pg_xen_wibble")
{
    private const uint ShaderChecksum = ProvingGroundXenMaterialLibrary.WibbleShader;
    private const uint DiffuseTexture = 0x605FF4A9;
    private const uint MaskTexture = 0xD729D3B1;
    internal const float Period = 8f;

    internal float Threshold => Reference * (1f / 255f);

    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["checksum"] = Checksum,
        ["shaderChecksum"] = ShaderChecksum,
        ["timeInput"] = "g_Time.x",
        ["velocityV"] = VelocityV,
        ["wrapPeriod"] = Period,
        ["specularPower"] = SpecularPower,
        ["diffuseTexture"] = DiffuseTexture,
        ["maskTexture"] = MaskTexture,
        ["diffuseSourceUv"] = 1,
        ["diffuseClampV"] = ClampV,
        ["alphaReference"] = Reference,
        ["alphaThreshold"] = Threshold,
        ["alphaComparison"] = "greater",
        ["blendMode"] = 1,
        ["depthWrite"] = true
    };

    internal static void Apply(ModelDocument document, RenderMaterial material, XbxMaterial source)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsProvingGroundXenPark: true } ||
            source.Checksum is not (0x55F3DE78 or 0xC8CC1926 or 0xD1D72867 or 0xAC3D0627) ||
            source.ProvingGroundDiffuseUv != 1 || source.ProvingGroundDiffuseTiling != 1f ||
            source.Passes is not [{ UAddressing: 1, VAddressing: 1 or 3 } pass] ||
            source.NextGenXen is not
            {
                ShaderChecksum: ShaderChecksum,
                DiffuseTextureIndex: 0,
                TextureChecksums: [DiffuseTexture, MaskTexture, MaskTexture],
                RenderState: [0, 0x0C, 0, 0, 1, 0],
                ProvingGroundAlphaReference: { } reference,
                PixelProperties: [{ X: 1f or 15f } specular],
                VertexProperties:
                [
                    { X: 0f }, { X: 0f }, { X: 0f }, { X: 0f },
                    { X: var velocity }, { X: 0f }, { X: 0f }, { X: 0f }
                ]
            } || reference is not (100 or 150) ||
            !float.IsFinite(velocity) || velocity <= 0f ||
            material.BaseColor != Vector4.One ||
            material.TextureIndex is not { } texture ||
            document.Textures[texture] is not { NativeChecksum: DiffuseTexture, PngBytes: { Length: > 0 } png } original)
        {
            return;
        }

        var wibble = new ProvingGroundXenWibble(source.Checksum, velocity, reference, specular.X, pass.VAddressing == 3);
        if (wibble.ClampV)
        {
            material.TextureIndex = ModelDocumentGeometryAdapter.AddTexture(document, original.Name + "_clamp_v",
                png, DiffuseTexture, ModelTextureWrap.Repeat, ModelTextureWrap.ClampToEdge,
                nearestFilter: original.NearestFilter, distinguishChecksumVariantsByName: true);
        }
        material.AlphaMode = ModelAlphaMode.Blend;
        material.AlphaCutoff = wibble.Threshold;
        material.NativeMetadata.Add(wibble);
    }
}
