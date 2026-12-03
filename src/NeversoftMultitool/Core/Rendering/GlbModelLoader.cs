using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.IO;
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

    public static RenderScene Load(ModelRoot model, Animation? animation, float time)
    {
        var scene = new RenderScene();
        var nativeLocals = EvaluateNativePose(model, animation, time);

        foreach (var node in model.LogicalNodes)
        {
            if (node.Mesh == null)
            {
                continue;
            }

            // Compute world transform for this node
            var worldMatrix = GetWorldTransform(node, animation, time, nativeLocals);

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
                    jointWorldTransforms[j] = GetWorldTransform(jointNode, animation, time, nativeLocals);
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
                    morphWeights, node.Name);
                if (submesh != null)
                {
                    scene.Submeshes.Add(submesh);
                    scene.ExpandBounds(submesh.Positions);
                }
            }
        }

        return scene;
    }

    internal static Matrix4x4 EvaluateAnimatedWorldMatrixForTesting(
        Node node, Animation animation, float time)
    {
        var cache = AnimationKeyframeCache.Build(animation);
        return EvaluateWorldMatrix(node, cache, time);
    }

    private static RenderSubmesh? LoadPrimitive(MeshPrimitive prim, Matrix4x4 worldMatrix,
        Skin? skin, Matrix4x4[]? jointWorldTransforms, Matrix4x4[]? inverseBindMatrices,
        Matrix4x4[]? jointNormalTransforms, IReadOnlyList<float>? morphWeights,
        string? nodeName)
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
        var colorAccessor = ResolvePortableColorAccessor(prim);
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

        if (material != null)
        {
            // Alpha mode
            alphaMode = material.Alpha switch
            {
                AlphaMode.MASK => 1,
                AlphaMode.BLEND => 1, // treat BLEND as MASK for now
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

                var tex = pbr.Value.Texture;
                if (tex != null)
                {
                    var imgContent = tex.PrimaryImage?.Content;
                    if (imgContent is { Content.IsEmpty: false })
                    {
                        var encoded = imgContent.Value.Content;
                        if (!ImageFrameDecoder.TryDetectFormat(encoded.Span, out var format))
                        {
                            throw new InvalidDataException("The embedded GLB texture is not a supported image.");
                        }
                        using var input = new BorrowedMemoryReadStream(encoded);
                        var img = ImageFrameDecoder.DecodeFirstFrame(input, format!,
                            validateCompleteImage: true, skipMetadata: false);
                        textureWidth = img.Width;
                        textureHeight = img.Height;
                        textureData = img.Pixels.ToArray();
                    }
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
            IsUnlit = material?.Unlit == true,
            TexCoords = texCoords,
            TextureData = textureData,
            TextureWidth = textureWidth,
            TextureHeight = textureHeight,
            BaseColorR = baseColorR,
            BaseColorG = baseColorG,
            BaseColorB = baseColorB,
            BaseColorA = baseColorA,
            AlphaMode = alphaMode,
            AlphaCutoff = alphaCutoff,
            NodeName = nodeName,
            MeshName = prim.LogicalParent?.Name
        };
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

    private static Dictionary<int, Matrix4x4>? EvaluateNativePose(ModelRoot model, Animation? animation, float time)
    {
        if (animation?.Extras is not JsonObject extras
            || !extras.TryGetPropertyValue(PspNativePoseAnimation.MetadataKey, out var json))
        {
            return null;
        }

        var pose = PspNativePoseAnimation.FromJson(json, model.LogicalNodes.Count, out var nodes);
        for (var i = 0; i < nodes.Length; i++)
        {
            var parent = model.LogicalNodes[nodes[i]].VisualParent;
            if (pose.Parents[i] < 0
                    ? parent != null && nodes.Contains(parent.LogicalIndex)
                    : parent?.LogicalIndex != nodes[pose.Parents[i]])
            {
                throw new InvalidDataException("PSP native pose does not match the emitted node hierarchy.");
            }
        }

        var matrices = pose.Evaluate(time);
        return nodes.Select((node, index) => (node, matrix: matrices[index]))
            .ToDictionary(pair => pair.node, pair => pair.matrix);
    }

    private static Matrix4x4 GetWorldTransform(
        Node node, Animation? animation = null, float time = 0f,
        IReadOnlyDictionary<int, Matrix4x4>? nativeLocals = null)
    {
        var transform = GetLocalTransform(node, animation, time, nativeLocals);
        var current = node.VisualParent;
        while (current != null)
        {
            transform *= GetLocalTransform(current, animation, time, nativeLocals);
            current = current.VisualParent;
        }

        return transform;
    }

    private static Matrix4x4 GetLocalTransform(
        Node node, Animation? animation, float time, IReadOnlyDictionary<int, Matrix4x4>? nativeLocals)
    {
        if (nativeLocals != null && nativeLocals.TryGetValue(node.LogicalIndex, out var native))
        {
            return native;
        }

        if (animation == null)
        {
            return node.LocalMatrix;
        }

        var curves = node.GetCurveSamplers(animation);
        return curves.HasTransformCurves
            ? curves.GetLocalTransform(time).Matrix
            : node.LocalMatrix;
    }

    private static Matrix4x4 EvaluateWorldMatrix(
        Node node, AnimationKeyframeCache cache, float time)
    {
        var localMatrix = EvaluateLocalMatrix(node, cache, time);
        var current = node.VisualParent;
        while (current != null)
        {
            localMatrix *= EvaluateLocalMatrix(current, cache, time);
            current = current.VisualParent;
        }

        return localMatrix;
    }

    private static Matrix4x4 EvaluateLocalMatrix(
        Node node, AnimationKeyframeCache cache, float time)
    {
        var idx = node.LogicalIndex;

        var translation = cache.SampleTranslation(idx, time) ?? node.LocalTransform.Translation;
        var rotation = cache.SampleRotation(idx, time) ?? node.LocalTransform.Rotation;
        var scale = cache.SampleScale(idx, time) ?? node.LocalTransform.Scale;

        return Matrix4x4.CreateScale(scale)
               * Matrix4x4.CreateFromQuaternion(rotation)
               * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>
    ///     Pre-cached animation keyframe arrays indexed by node LogicalIndex.
    ///     Provides SLERP for rotation and LERP for translation/scale,
    ///     replacing SharpGLTF's built-in NLERP quaternion interpolation.
    /// </summary>
    private sealed class AnimationKeyframeCache
    {
        private readonly Dictionary<int, RotationTrack> _rotations = new();
        private readonly Dictionary<int, VectorTrack> _scales = new();
        private readonly Dictionary<int, VectorTrack> _translations = new();

        public static AnimationKeyframeCache Build(Animation animation)
        {
            var cache = new AnimationKeyframeCache();
            foreach (var channel in animation.Channels)
            {
                var nodeIdx = channel.TargetNode.LogicalIndex;
                switch (channel.TargetNodePath)
                {
                    case PropertyPath.rotation:
                        {
                            var sampler = channel.GetRotationSampler();
                            cache._rotations[nodeIdx] = new RotationTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                    case PropertyPath.translation:
                        {
                            var sampler = channel.GetTranslationSampler();
                            cache._translations[nodeIdx] = new VectorTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                    case PropertyPath.scale:
                        {
                            var sampler = channel.GetScaleSampler();
                            cache._scales[nodeIdx] = new VectorTrack(
                                sampler.GetLinearKeys().ToArray(),
                                sampler.InterpolationMode == AnimationInterpolationMode.STEP);
                            break;
                        }
                }
            }

            return cache;
        }

        public Quaternion? SampleRotation(int nodeIdx, float time)
        {
            if (!_rotations.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            var keys = track.Keys;
            if (keys.Length == 1)
            {
                return keys[0].Value;
            }

            if (time <= keys[0].Time)
            {
                return keys[0].Value;
            }

            if (time >= keys[^1].Time)
            {
                return keys[^1].Value;
            }

            for (var i = 0; i < keys.Length - 1; i++)
            {
                if (time < keys[i + 1].Time)
                {
                    if (track.Step)
                    {
                        return keys[i].Value;
                    }

                    var t = (time - keys[i].Time) / (keys[i + 1].Time - keys[i].Time);
                    return Quaternion.Slerp(keys[i].Value, keys[i + 1].Value, t);
                }
            }

            return keys[^1].Value;
        }

        public Vector3? SampleTranslation(int nodeIdx, float time)
        {
            if (!_translations.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            return SampleVector3(track, time);
        }

        public Vector3? SampleScale(int nodeIdx, float time)
        {
            if (!_scales.TryGetValue(nodeIdx, out var track) || track.Keys.Length == 0)
            {
                return null;
            }

            return SampleVector3(track, time);
        }

        private static Vector3 SampleVector3(VectorTrack track, float time)
        {
            var keys = track.Keys;
            if (keys.Length == 1)
            {
                return keys[0].Value;
            }

            if (time <= keys[0].Time)
            {
                return keys[0].Value;
            }

            if (time >= keys[^1].Time)
            {
                return keys[^1].Value;
            }

            for (var i = 0; i < keys.Length - 1; i++)
            {
                if (time < keys[i + 1].Time)
                {
                    if (track.Step)
                    {
                        return keys[i].Value;
                    }

                    var t = (time - keys[i].Time) / (keys[i + 1].Time - keys[i].Time);
                    return Vector3.Lerp(keys[i].Value, keys[i + 1].Value, t);
                }
            }

            return keys[^1].Value;
        }

        private readonly record struct RotationTrack(
            (float Time, Quaternion Value)[] Keys,
            bool Step);

        private readonly record struct VectorTrack(
            (float Time, Vector3 Value)[] Keys,
            bool Step);
    }
}
