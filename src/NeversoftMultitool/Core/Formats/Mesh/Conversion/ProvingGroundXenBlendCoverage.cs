// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original alpha test and mask source for a qualified Xbox 360 Bedroom material.</summary>
internal sealed record ProvingGroundXenBlendCoverage(uint Checksum, uint Flags, byte Reference, uint? Mask)
    : NativeRenderMetadata("pg_xen_blend_coverage")
{
    internal bool DepthWrite => (Flags & 0x20) == 0;
    private float Threshold => Reference * (1f / 255f);

    // The native setter multiplies by a single-precision reciprocal. The preview comparison is inclusive.
    internal float? PreviewCutoff => Reference == 0 ? null : MathF.BitIncrement(Threshold);

    internal Dictionary<string, object?> ToDictionary() => new()
    {
        ["kind"] = Kind,
        ["checksum"] = Checksum,
        ["flags"] = Flags,
        ["alphaReference"] = Reference,
        ["alphaThreshold"] = Threshold,
        ["alphaComparison"] = "greater",
        ["blendMode"] = 3,
        ["depthWrite"] = DepthWrite,
        ["maskTexture"] = Mask
    };

    internal static void Apply(ModelDocument document, RenderMaterial material, XbxMaterial source)
    {
        if (document.NativeSource is not XbxSceneNativeSource { IsProvingGroundXenPark: true } native ||
            material.TextureIndex is not { } texture ||
            source.NextGenXen is not
            {
                DiffuseTextureIndex: 0,
                ProvingGroundAlphaReference: { } reference,
                RenderState: [0, 4 or 5, 0, 0, 3, 0]
            } shader || material.BaseColor.W is not (> 0f and <= 1f) ||
            shader.TextureChecksums.Count == 0 ||
            document.Textures[texture].NativeChecksum != shader.TextureChecksums[0])
        {
            return;
        }

        uint? mask = null;
        if (shader.ShaderChecksum == 0x97ACA7E4)
        {
            // D_3ChkBox_Pass1 multiplies diffuse alpha, mask red, material alpha and vertex alpha.
            // The Bedroom shadows tint to black and bind one opaque image to both samplers.
            if (reference != 0 || material.BaseColor with { W = 0f } != Vector4.Zero ||
                shader.TextureChecksums is not [var diffuse, var maskChecksum, 0xD729D3B1] ||
                diffuse != maskChecksum || diffuse is not (0xD300C51D or 0x0E36374B) ||
                !HasCoincidentMaskUvs(native.Scene, source.Checksum) ||
                !TryUseRedMask(document, material, texture, diffuse))
            {
                return;
            }
            mask = maskChecksum;
        }
        else if (shader.ShaderChecksum != 0xE0AB9772 || source.Checksum != 0x44982A95 ||
                 shader.TextureChecksums is not [0x13210239, 0xD729D3B1] || reference != 100)
        {
            return;
        }

        var coverage = new ProvingGroundXenBlendCoverage(source.Checksum, shader.RenderState[1], reference, mask);
        material.AlphaMode = ModelAlphaMode.Blend;
        material.AlphaCutoff = coverage.Threshold;
        material.NativeMetadata.Add(coverage);
    }

    private static bool HasCoincidentMaskUvs(XbxScene.XbxScene scene, uint material)
    {
        var used = false;
        foreach (var draw in scene.Sectors.SelectMany(static sector => sector.Meshes))
        {
            if (draw.MaterialChecksum != material)
            {
                continue;
            }
            used = true;
            if (draw.P8XenUvDeclarations != 0x0828 || draw.ExtraTexCoords is not [var diffuse, var mask, ..] ||
                diffuse.Length != draw.Vertices.Length || !diffuse.AsSpan().SequenceEqual(mask))
            {
                return false;
            }
        }
        return used;
    }

    private static bool TryUseRedMask(ModelDocument document, RenderMaterial material, int textureIndex, uint checksum)
    {
        var name = $"pg_xen_opacity_{checksum:X8}";
        var existing = document.Textures.FindIndex(texture => texture.Name == name && texture.NativeChecksum == checksum);
        if (existing >= 0)
        {
            material.TextureIndex = existing;
            return true;
        }
        var texture = document.Textures[textureIndex];
        if (texture.PngBytes is not { Length: > 0 } png)
        {
            return false;
        }
        using var image = Image.Load<Rgba32>(png);
        var opaque = true;
        image.ProcessPixelRows(rows =>
        {
            for (var row = 0; row < rows.Height; row++)
            {
                var pixels = rows.GetRowSpan(row);
                for (var i = 0; i < pixels.Length; i++)
                {
                    var pixel = pixels[i];
                    opaque &= pixel.A == 255;
                    pixels[i] = new Rgba32(0, 0, 0, pixel.R);
                }
            }
        });
        if (!opaque)
        {
            return false;
        }
        using var output = new MemoryStream();
        image.SaveAsPng(output);
        material.TextureIndex = ModelDocumentGeometryAdapter.AddTexture(document, name, output.ToArray(), checksum,
            texture.WrapU, texture.WrapV, nearestFilter: texture.NearestFilter, distinguishChecksumVariantsByName: true);
        return true;
    }
}
