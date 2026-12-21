using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     Loads a GLB file via SharpGLTF Schema2 API into a <see cref="RenderScene" />
///     ready for software rasterization. Handles both rigid and skinned meshes.
/// </summary>
internal static class GlbModelLoader
{
    public static RenderScene Load(string glbPath)
    {
        var model = ModelRoot.Load(glbPath);
        return Load(model, null, 0f);
    }

    public static RenderScene Load(ModelRoot model, Animation? animation, float time, float? materialTime = null)
    {
        var scene = new RenderScene
        {
            WiiIndirectLighting = WiiGxIndirectLighting.Read(model.DefaultScene?.Extras),
            SkyBackdrop = GlbSky.ReadColor(model.DefaultScene?.Extras, GlbSky.BackdropKey)
        };
        var nativeLocals = GlbAnimationPose.EvaluateNativePose(model, animation, time);
        var overlayImages = new Dictionary<int, DecodedImage>();
        var fourLayers = new WiiGxFourLayerLoader(model, materialTime ?? time);
        var indirectMaterials = new WiiGxIndirectMaterialLoader(model);

        foreach (var node in model.LogicalNodes)
        {
            if (node.Mesh == null)
            {
                continue;
            }

            // Compute world transform for this node
            var worldMatrix = GlbAnimationPose.GetWorldTransform(node, animation, time, nativeLocals);
            var skyLayer = GlbSky.LayerOf(node);
            if (skyLayer is not null)
            {
                scene.SkyBackdrop ??= GlbSky.ReadColor(node.Mesh.Extras, GlbSky.LayerColorKey);
            }

            // Check if this node uses skinning
            var skin = node.Skin;
            Matrix4x4[]? jointWorldTransforms = null;
            Matrix4x4[]? inverseBindMatrices = null;
            Matrix4x4[]? jointNormalTransforms = null;

            if (skin != null)
            {
                var jointCount = skin.JointsCount;
                jointWorldTransforms = new Matrix4x4[jointCount];
                inverseBindMatrices = new Matrix4x4[jointCount];
                jointNormalTransforms = new Matrix4x4[jointCount];

                for (var j = 0; j < jointCount; j++)
                {
                    var (jointNode, ibm) = skin.GetJoint(j);
                    jointWorldTransforms[j] = GlbAnimationPose.GetWorldTransform(jointNode, animation, time, nativeLocals);
                    inverseBindMatrices[j] = ibm;
                    jointNormalTransforms[j] = CreateNormalMatrix(ibm * jointWorldTransforms[j]);
                }
            }

            // Resolved once per node: every primitive under a mesh shares the
            // node's weights, and sampling the curve is the expensive part.
            var morphWeights = GlbMorphTargets.ResolveWeights(node, animation, time);

            foreach (var prim in node.Mesh.Primitives)
            {
                var submesh = LoadPrimitive(prim, worldMatrix, skin,
                    jointWorldTransforms, inverseBindMatrices, jointNormalTransforms,
                    morphWeights, node.Name, overlayImages, fourLayers, scene.WiiIndirectLighting, indirectMaterials,
                    skyLayer);
                if (submesh != null)
                {
                    scene.Submeshes.Add(submesh);
                    if (skyLayer is null)
                    {
                        scene.ExpandBounds(submesh.Positions);
                    }
                }
            }
        }

        // The sky follows the camera, so it has no place in the bounds unless it is all there is.
        if (!scene.HasWorld)
        {
            foreach (var submesh in scene.Submeshes)
            {
                scene.ExpandBounds(submesh.Positions);
            }
        }

        return scene;
    }

    internal static Matrix4x4 EvaluateAnimatedWorldMatrixForTesting(
        Node node, Animation animation, float time) =>
        GlbAnimationPose.EvaluateAnimatedWorldMatrix(node, animation, time);

    private static RenderSubmesh? LoadPrimitive(MeshPrimitive prim, Matrix4x4 worldMatrix,
        Skin? skin, Matrix4x4[]? jointWorldTransforms, Matrix4x4[]? inverseBindMatrices,
        Matrix4x4[]? jointNormalTransforms, IReadOnlyList<float>? morphWeights,
        string? nodeName, Dictionary<int, DecodedImage> overlayImages, WiiGxFourLayerLoader fourLayers,
        WiiGxIndirectLighting? indirectLighting, WiiGxIndirectMaterialLoader indirectMaterials, int? skyLayer)
    {
        var posAccessor = prim.GetVertexAccessor("POSITION");
        if (posAccessor == null)
        {
            return null;
        }

        IReadOnlyList<Vector3> rawPositions = posAccessor.AsVector3Array();
        var vertexCount = rawPositions.Count;

        // Morph deltas are in the mesh's own space, so they land before skinning
        // and before the node transform.
        if (morphWeights != null)
        {
            rawPositions = GlbMorphTargets.Apply(prim, "POSITION", rawPositions, morphWeights)
                           ?? rawPositions;
        }

        // Read optional attributes
        var normalAccessor = prim.GetVertexAccessor("NORMAL");
        var overlay = skin is null && prim.MorphTargetsCount == 0
            ? ReadWiiOverlay(prim, vertexCount, worldMatrix, overlayImages) : null;
        var fourLayer = skin is null && prim.MorphTargetsCount == 0 ? fourLayers.Read(prim, vertexCount, worldMatrix) : null;
        var indirect = skin is null && prim.MorphTargetsCount == 0 && worldMatrix.IsIdentity
            ? WiiGxIndirectGeometry.Read(prim, vertexCount, indirectLighting, indirectMaterials) : null;
        var colorAccessor = overlay is null && fourLayer is null && indirect is null ? ResolvePortableColorAccessor(prim)
            : prim.GetVertexAccessor(PsxOverbrightVertexColor1Texture1.AttributeName) ?? prim.GetVertexAccessor("COLOR_0");
        var jointsAccessor = prim.GetVertexAccessor("JOINTS_0");
        var weightsAccessor = prim.GetVertexAccessor("WEIGHTS_0");

        // Read triangle indices
        var indexAccessor = prim.IndexAccessor;
        int[] triangles;
        if (indexAccessor != null)
        {
            var indices = indexAccessor.AsIndicesArray();
            triangles = new int[indices.Count];
            for (var i = 0; i < indices.Count; i++)
            {
                triangles[i] = (int)indices[i];
            }
        }
        else
        {
            // Non-indexed: sequential 0,1,2,3,4,5,...
            triangles = new int[vertexCount];
            for (var i = 0; i < vertexCount; i++)
            {
                triangles[i] = i;
            }
        }

        // Transform positions to world space
        var positions = new float[vertexCount * 3];

        if (skin != null && jointsAccessor != null && weightsAccessor != null &&
            jointWorldTransforms != null && inverseBindMatrices != null)
        {
            // Skinned mesh: apply joint transforms
            var joints = jointsAccessor.AsVector4Array();
            var weights = weightsAccessor.AsVector4Array();

            for (var i = 0; i < vertexCount; i++)
            {
                var pos = rawPositions[i];
                var j = joints[i];
                var w = weights[i];

                var skinned = Vector3.Zero;
                ApplyJointWeight(ref skinned, pos, (int)j.X, w.X,
                    jointWorldTransforms, inverseBindMatrices);
                ApplyJointWeight(ref skinned, pos, (int)j.Y, w.Y,
                    jointWorldTransforms, inverseBindMatrices);
                ApplyJointWeight(ref skinned, pos, (int)j.Z, w.Z,
                    jointWorldTransforms, inverseBindMatrices);
                ApplyJointWeight(ref skinned, pos, (int)j.W, w.W,
                    jointWorldTransforms, inverseBindMatrices);

                positions[i * 3] = skinned.X;
                positions[i * 3 + 1] = skinned.Y;
                positions[i * 3 + 2] = skinned.Z;
            }
        }
        else
        {
            // Rigid mesh: apply node world transform
            for (var i = 0; i < vertexCount; i++)
            {
                var pos = Vector3.Transform(rawPositions[i], worldMatrix);
                positions[i * 3] = pos.X;
                positions[i * 3 + 1] = pos.Y;
                positions[i * 3 + 2] = pos.Z;
            }
        }

        // Transform normals
        float[]? normals = null;
        if (normalAccessor != null)
        {
            IReadOnlyList<Vector3> rawNormals = normalAccessor.AsVector3Array();
            if (morphWeights != null)
            {
                rawNormals = GlbMorphTargets.Apply(prim, "NORMAL", rawNormals, morphWeights)
                             ?? rawNormals;
            }

            normals = new float[vertexCount * 3];

            if (skin != null && jointsAccessor != null && weightsAccessor != null &&
                jointWorldTransforms != null && inverseBindMatrices != null && jointNormalTransforms != null)
            {
                // Skinned normals: apply each joint's inverse-transpose transform.
                var joints = jointsAccessor.AsVector4Array();
                var weights = weightsAccessor.AsVector4Array();

                for (var i = 0; i < vertexCount; i++)
                {
                    var nrm = rawNormals[i];
                    var j = joints[i];
                    var w = weights[i];

                    var skinned = Vector3.Zero;
                    ApplyJointWeightNormal(ref skinned, nrm, (int)j.X, w.X,
                        jointNormalTransforms);
                    ApplyJointWeightNormal(ref skinned, nrm, (int)j.Y, w.Y,
                        jointNormalTransforms);
                    ApplyJointWeightNormal(ref skinned, nrm, (int)j.Z, w.Z,
                        jointNormalTransforms);
                    ApplyJointWeightNormal(ref skinned, nrm, (int)j.W, w.W,
                        jointNormalTransforms);

                    var len = skinned.Length();
                    if (len > 0.001f)
                    {
                        skinned /= len;
                    }

                    normals[i * 3] = skinned.X;
                    normals[i * 3 + 1] = skinned.Y;
                    normals[i * 3 + 2] = skinned.Z;
                }
            }
            else
            {
                var normalMatrix = CreateNormalMatrix(worldMatrix);
                for (var i = 0; i < vertexCount; i++)
                {
                    var n = Vector3.TransformNormal(rawNormals[i], normalMatrix);
                    var len = n.Length();
                    if (len > 0.001f)
                    {
                        n /= len;
                    }

                    normals[i * 3] = n.X;
                    normals[i * 3 + 1] = n.Y;
                    normals[i * 3 + 2] = n.Z;
                }
            }
        }

        // The live WebGL viewer understands raw PS1 packet RGB. The software
        // renderer does not emulate that GPU path, so it consumes the linear
        // COLOR_0 fallback. Retain the legacy extended-colour path only for
        // non-packet custom attributes that actually contain values above one.
        float[]? vertexColors = null;
        if (colorAccessor != null)
        {
            var rawColors = colorAccessor.AsVector4Array();
            vertexColors = new float[vertexCount * 4];
            for (var i = 0; i < vertexCount; i++)
            {
                var c = rawColors[i];
                vertexColors[i * 4] = c.X;
                vertexColors[i * 4 + 1] = c.Y;
                vertexColors[i * 4 + 2] = c.Z;
                vertexColors[i * 4 + 3] = c.W;
            }
        }

        // Read texture coordinates
        float[]? texCoords = null;
        var uvAccessor = prim.GetVertexAccessor("TEXCOORD_0");
        if (uvAccessor != null)
        {
            var rawUvs = uvAccessor.AsVector2Array();
            texCoords = new float[vertexCount * 2];
            for (var i = 0; i < vertexCount; i++)
            {
                texCoords[i * 2] = rawUvs[i].X;
                texCoords[i * 2 + 1] = rawUvs[i].Y;
            }
        }

        // Read material properties
        var material = prim.Material;
        var isDoubleSided = material?.DoubleSided ?? false;
        var baseColorR = 1f;
        var baseColorG = 1f;
        var baseColorB = 1f;
        var baseColorA = 1f;
        var alphaMode = 0; // OPAQUE
        var alphaCutoff = 0.5f;
        byte[]? textureData = null;
        var textureWidth = 0;
        var textureHeight = 0;
        TextureSampler? sampler = null;

        if (material != null)
        {
            // Alpha mode
            alphaMode = material.Alpha switch
            {
                AlphaMode.MASK => 1,
                AlphaMode.BLEND => 2,
                _ => 0
            };
            alphaCutoff = material.AlphaCutoff;

            // PBR base color factor + texture
            var pbr = material.FindChannel("BaseColor");
            if (pbr != null)
            {
                var factor = pbr.Value.Color;
                baseColorR = factor.X;
                baseColorG = factor.Y;
                baseColorB = factor.Z;
                baseColorA = factor.W;

                sampler = pbr.Value.TextureSampler;
                if (DecodeTexture(pbr.Value.Texture) is { } image)
                {
                    textureWidth = image.Width;
                    textureHeight = image.Height;
                    textureData = image.Pixels.ToArray();
                }
            }
        }

        return new RenderSubmesh
        {
            Positions = positions,
            Triangles = triangles,
            Normals = normals,
            VertexColors = vertexColors,
            IsDoubleSided = isDoubleSided,
            IsUnlit = skyLayer is not null || material?.Unlit == true,
            TexCoords = texCoords,
            WiiOverlay = overlay,
            WiiFourLayer = fourLayer,
            WiiIndirect = indirect,
            TextureData = textureData,
            TextureWidth = textureWidth,
            TextureHeight = textureHeight,
            WrapU = sampler?.WrapS ?? TextureWrapMode.REPEAT,
            WrapV = sampler?.WrapT ?? TextureWrapMode.REPEAT,
            IsNearestFiltered = sampler?.MagFilter == TextureInterpolationFilter.NEAREST,
            BaseColorR = baseColorR,
            BaseColorG = baseColorG,
            BaseColorB = baseColorB,
            BaseColorA = baseColorA,
            AlphaMode = alphaMode,
            AlphaCutoff = alphaCutoff,
            NodeName = nodeName,
            MeshName = prim.LogicalParent?.Name,
            SkyLayer = skyLayer,
            SkyOrigin = worldMatrix.Translation
        };
    }

    private static DecodedImage? DecodeTexture(Texture? texture)
    {
        if (texture?.PrimaryImage?.Content is not { Content.IsEmpty: false } image)
        {
            return null;
        }
        return DecodeImage(image.Content);
    }

    internal static DecodedImage DecodeImage(ReadOnlyMemory<byte> encoded)
    {
        if (!ImageFrameDecoder.TryDetectFormat(encoded.Span, out var format))
        {
            throw new InvalidDataException("The embedded GLB texture is not a supported image.");
        }
        using var input = new BorrowedMemoryReadStream(encoded);
        return ImageFrameDecoder.DecodeFirstFrame(input, format!, validateCompleteImage: true, skipMetadata: false);
    }

    private static WiiGxOverlayRaster? ReadWiiOverlay(MeshPrimitive prim, int count, Matrix4x4 worldMatrix,
        Dictionary<int, DecodedImage> images)
    {
        var material = prim.Material;
        if (material is not { Alpha: AlphaMode.OPAQUE, Extras: JsonObject extras } ||
            extras[WiiGxOverlayExport.MaterialKey] is not JsonObject state ||
            state["kind"] is not JsonValue kind || !kind.TryGetValue<string>(out var name) || name != "wii_gx_overlay" ||
            state["cullFront"] is not JsonValue cull || !cull.TryGetValue<bool>(out var front) || !front ||
            state["depthWrite"] is not JsonValue depth || !depth.TryGetValue<bool>(out var write) || !write ||
            state["overlayTexture"] is not JsonValue slot || !slot.TryGetValue<int>(out var index) ||
            (uint)index >= (uint)material.LogicalParent.LogicalTextures.Count ||
            material.FindChannel("BaseColor") is not { Texture.PrimaryImage.Content.Content.IsEmpty: false, TextureCoordinate: 0 } ||
            prim.GetVertexAccessor("COLOR_0") is not { Dimensions: DimensionType.VEC4 } color || color.Count != count ||
            prim.GetVertexAccessor("TEXCOORD_0") is not { Dimensions: DimensionType.VEC2 } uv || uv.Count != count ||
            prim.GetVertexAccessor("TEXCOORD_1") is not { Dimensions: DimensionType.VEC2 } second || second.Count != count)
        {
            return null;
        }
        var raw = prim.GetVertexAccessor(PsxOverbrightVertexColor1Texture1.AttributeName);
        if (raw is not null && (raw.Count != count || raw.Dimensions != DimensionType.VEC4))
        {
            return null;
        }
        var uvs = second.AsVector2Array().ToArray();
        if (uvs.Any(NonFinite) || uv.AsVector2Array().Any(NonFinite))
        {
            return null;
        }
        if (!images.TryGetValue(index, out var image))
        {
            image = DecodeTexture(material.LogicalParent.LogicalTextures[index]);
            if (image is null)
            {
                return null;
            }
            images.Add(index, image);
        }
        return new WiiGxOverlayRaster(uvs, image, worldMatrix.GetDeterminant() < 0);

        static bool NonFinite(Vector2 value) => !float.IsFinite(value.X) || !float.IsFinite(value.Y);
    }

    private static Accessor? ResolvePortableColorAccessor(MeshPrimitive primitive)
    {
        var portable = primitive.GetVertexAccessor("COLOR_0");
        var custom = primitive.GetVertexAccessor(
            PsxOverbrightVertexColor1Texture1.AttributeName);
        if (custom == null)
        {
            return portable;
        }

        var flags = primitive.GetVertexAccessor(
            PsxOverbrightVertexColor1Texture1.FlagsAttributeName);
        if (flags?.AsVector4Array().Any(static value => value.Z >= 0.5f) == true)
        {
            return portable ?? custom;
        }

        // Read compatibility for GLBs written before the Blender-safe carrier
        // rewrite. New files use normalized COLOR_1 and never emit this custom
        // semantic.
        var legacyFlags = primitive.GetVertexAccessor("_PSX_FLAGS_0");
        if (legacyFlags?.AsVector3Array().Any(static value => value.Z >= 0.5f) == true)
        {
            return portable ?? custom;
        }

        var customColors = custom.AsVector4Array();
        return customColors.Any(static color =>
            color.X is < 0f or > 1f ||
            color.Y is < 0f or > 1f ||
            color.Z is < 0f or > 1f ||
            color.W is < 0f or > 1f)
            ? custom
            : portable ?? custom;
    }

    private static void ApplyJointWeightNormal(ref Vector3 result, Vector3 normal,
        int jointIndex, float weight, Matrix4x4[] jointNormalTransforms)
    {
        if (weight <= 0 || jointIndex < 0 || jointIndex >= jointNormalTransforms.Length)
        {
            return;
        }

        result += Vector3.TransformNormal(normal, jointNormalTransforms[jointIndex]) * weight;
    }

    private static Matrix4x4 CreateNormalMatrix(Matrix4x4 transform)
    {
        return Matrix4x4.Invert(transform, out var inverse)
            ? Matrix4x4.Transpose(inverse)
            : transform;
    }

    private static void ApplyJointWeight(ref Vector3 result, Vector3 position,
        int jointIndex, float weight,
        Matrix4x4[] jointWorldTransforms, Matrix4x4[] inverseBindMatrices)
    {
        if (weight <= 0 || jointIndex < 0 || jointIndex >= jointWorldTransforms.Length)
        {
            return;
        }

        // skinned_pos = sum(weight_i * jointWorld_i * IBM_i * vertex)
        var skinMatrix = inverseBindMatrices[jointIndex] * jointWorldTransforms[jointIndex];
        result += Vector3.Transform(position, skinMatrix) * weight;
    }
}
