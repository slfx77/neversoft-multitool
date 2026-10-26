// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the immutable source program after ordinary world composition rebases typed base bindings.</summary>
internal sealed record DdmNativeMaterial(DdmSourceAlphaMode Alpha, SceneTextureBinding? Detail, float DetailScale,
    Vector3 SphereCenter, float SphereRadius, bool PolygonOffset, bool DoubleSided)
{
    /// <summary>Maps Shared's stock-raster face filter to the original opposite clockwise front convention.</summary>
    internal static InspectionTriangleFaces SourceInspectionFaces(InspectionTriangleFaces faces) => faces switch
    {
        InspectionTriangleFaces.Front => InspectionTriangleFaces.Back,
        InspectionTriangleFaces.Back => InspectionTriangleFaces.Front,
        InspectionTriangleFaces.Both => InspectionTriangleFaces.Both,
        _ => throw new ArgumentOutOfRangeException(nameof(faces))
    };

    /// <summary>Includes exact consumed DDS bytes, including detail companions, in the existing thumbnail recipe.</summary>
    internal static string TextureDigest(SharedModelDocument document)
    {
        var identities = document.Images.Select(static image => JsonNode.Parse(image.ExtrasJson ?? "{}")?["ddmOriginalDdsSha256"]?.GetValue<string>()
            ?? throw new InvalidDataException("A DDM source texture lacks its original-content identity."));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";", identities.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))));
    }

    /// <summary>Validates the source program and its composition-relative texture bindings.</summary>
    internal static DdmNativeMaterial Read(SharedModelDocument document, SceneMaterial material)
    {
        var json = JsonNode.Parse(material.ExtrasJson ?? "{}")?["ddmNative"] as JsonObject
            ?? throw new InvalidDataException("The DDM native program declaration is absent.");
        if (json["version"]!.GetValue<int>() != 1)
        {
            throw new InvalidDataException("The DDM native program version is unsupported.");
        }
        if (json["runtimeProfile"]?.GetValue<string>() != "thps2x-normal-startup")
        {
            throw new InvalidDataException("The DDM native program requires the original normal-startup raster profile.");
        }
        var mode = (DdmSourceAlphaMode)json["alphaMode"]!.GetValue<int>();
        if (mode is < DdmSourceAlphaMode.Opaque or > DdmSourceAlphaMode.Additive)
        {
            throw new InvalidDataException("The DDM native alpha state is unknown.");
        }
        var expectedAlpha = mode switch
        {
            DdmSourceAlphaMode.Cutout => SceneAlphaMode.Mask,
            DdmSourceAlphaMode.AlphaBlend => SceneAlphaMode.Blend,
            DdmSourceAlphaMode.Additive => SceneAlphaMode.Additive,
            _ => SceneAlphaMode.Opaque
        };
        if (material.AlphaMode != expectedAlpha || !material.Unlit || material.BaseColor != Vector4.One ||
            material.DoubleSided != ((json["sourceFlags"]!.GetValue<uint>() & 2) != 0))
        {
            throw new InvalidDataException("The DDM source program and portable scheduling declarations disagree.");
        }
        SceneTextureBinding? detail = null;
        if (json["detailIdentity"] is { } id)
        {
            var basis = material.Texture ?? throw new InvalidDataException("A DDM detail stage requires its base binding.");
            var index = checked(basis.ImageIndex + json["detailImageOffset"]!.GetValue<int>());
            if ((uint)index >= (uint)document.Images.Count ||
                JsonNode.Parse(document.Images[index].ExtrasJson ?? "{}")?["ddmOriginalDdsSha256"]?.GetValue<string>() != id.GetValue<string>())
            {
                throw new InvalidDataException("The DDM detail binding no longer identifies its exact source image.");
            }
            var sampler = checked(basis.SamplerIndex + json["detailSamplerOffset"]!.GetValue<int>());
            if ((uint)sampler >= (uint)document.Samplers.Count || document.Samplers[sampler] !=
                new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, SceneTextureFilter.LinearMipmapLinear, SceneTextureFilter.Linear))
            {
                throw new InvalidDataException("The DDM detail binding no longer has its original wrap and trilinear sampler.");
            }
            detail = new SceneTextureBinding(index, sampler);
        }
        var scale = json["detailScale"]!.GetValue<float>();
        var radius = json["sphereRadius"]!.GetValue<float>();
        var center = new Vector3(json["sphereX"]!.GetValue<float>(), json["sphereY"]!.GetValue<float>(), json["sphereZ"]!.GetValue<float>());
        if (!float.IsFinite(scale) || !float.IsFinite(radius) || radius < 0 ||
            !float.IsFinite(center.X) || !float.IsFinite(center.Y) || !float.IsFinite(center.Z))
        {
            throw new InvalidDataException("The DDM native material contains nonfinite source state.");
        }
        return new DdmNativeMaterial(mode, detail, scale, center, radius, json["polygonOffset"]!.GetValue<bool>(), material.DoubleSided);
    }

    /// <summary>Exact retained source equations for review and independent scalar qualification; stock Shared shading does not consume them.</summary>
    internal SceneRenderState SourceRenderState()
    {
        var blended = Alpha is DdmSourceAlphaMode.AlphaBlend or DdmSourceAlphaMode.Additive;
        var equation = new SceneBlendEquation(new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.SourceAlpha),
            Alpha == DdmSourceAlphaMode.Additive ? SceneBlendTerm.One :
            new SceneBlendTerm(Vector4.One, -Vector4.One, SceneBlendInput.SourceAlpha));
        return new SceneRenderState(blend: new SceneBlendState(equation, equation, blended),
            alphaTest: Alpha == DdmSourceAlphaMode.Cutout ? new SceneAlphaTest(SceneCompareFunction.Greater, 149d / 255d, 149)
                : Alpha == DdmSourceAlphaMode.AlphaBlend ? new SceneAlphaTest(SceneCompareFunction.Greater, 0) : null,
            depth: new SceneDepthState(true, !blended, SceneCompareFunction.LessEqual,
                PolygonOffset ? -6 : 0, PolygonOffset ? -1.5 : 0),
            cull: DoubleSided ? SceneCullMode.None : SceneCullMode.Back, frontFace: SceneFaceWinding.Clockwise);
    }

    /// <summary>Independent scalar reference for the original texture stages; no color-space conversion is implicit.</summary>
    internal static Vector4 Evaluate(Vector4 vertex, Vector4 basis, Vector4? detail)
    {
        var color = Vector4.Clamp(vertex * basis, Vector4.Zero, Vector4.One);
        if (detail is { } value)
        {
            color.X = Math.Clamp(2 * color.X * value.X, 0, 1);
            color.Y = Math.Clamp(2 * color.Y * value.Y, 0, 1);
            color.Z = Math.Clamp(2 * color.Z * value.Z, 0, 1);
        }
        return color;
    }
}
