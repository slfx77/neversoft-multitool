using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SharpGLTF.Scenes;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Models;
using AlphaMode = SharpGLTF.Materials.AlphaMode;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

using GltfVertex = VertexBuilder<VertexPositionNormal, HighPrecisionVertexColor1Texture1, VertexEmpty>;
using PsxAnimatedGltfVertex = VertexBuilder<VertexPositionNormal, PsxAnimatedVertexColor1Texture1, VertexEmpty>;

public sealed class GltfModelExporter : IModelExporter
{
    private const float Ps2SubtractiveAlphaScale = 0.30f;

    private const string NativeJointMarker = "neversoftPspExportJoint";

    public MeshExportResult Export(ModelDocument document, MeshExportRequest request)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        return ExportGeneric(document, request);
    }

#pragma warning disable CA1822, S2325 // Preserve the public instance API used alongside Export.
    /// <summary>Builds the existing viewer-intent graph and encodes it through the shared GLB boundary.</summary>
    /// <param name="document">The retained complete source with its original normal option and selected clips.</param>
    /// <returns>The complete GLB bytes and submitted triangle count, or the existing empty result.</returns>
    /// <exception cref="Exception">Graph preparation or encoding fails without changing to another writer.</exception>
    public (byte[]? GlbBytes, int Triangles) BuildGlbBytes(ModelDocument document)
    {
        var (model, triangles, normalPolicy) = BuildGenericModel(document, GltfExportIntent.Viewer, CancellationToken.None);
        if (model == null)
        {
            return (null, 0);
        }

        if (triangles > 0 && !document.PreserveVertexNormals)
        {
            if (normalPolicy == GltfExportNormalPolicy.DdmVotes)
            {
                DdmNeutralSceneAdapter.ApplyNativeNormalSmoothing(model, document, CancellationToken.None);
            }
            else if (normalPolicy == GltfExportNormalPolicy.Compatibility)
            {
                GltfNormalSmoother.SmoothNormals(model);
            }
        }

        var intermediate = new GltfDocument(model, document.SourceKind.ToString(), document.Name, GltfExportIntent.Viewer);
        return (GltfExporter.Encode(intermediate), triangles);
    }
#pragma warning restore CA1822, S2325

    /// <summary>Builds and publishes the requested GLB using the existing naming, accounting and normal options.</summary>
    /// <param name="document">The retained original prepared geometry, materials, skins and selected clips.</param>
    /// <param name="request">The existing output directory, optional stem, overwrite convention and cancellation token.</param>
    /// <returns>The complete output paths and actual graph accounting.</returns>
    /// <exception cref="OperationCanceledException">Preparation or publication is canceled before completion.</exception>
    /// <exception cref="Exception">The selected graph construction or publication fails without fault-based fallback.</exception>
    private static MeshExportResult ExportGeneric(ModelDocument document, MeshExportRequest request)
    {
        var (model, triangles, normalPolicy) = BuildGenericModel(document, GltfExportIntent.Interchange, request.CancellationToken);
        Directory.CreateDirectory(request.OutputDirectory);
        if (model == null)
        {
            return MeshExportResult.Empty;
        }

        if (triangles > 0 && !document.PreserveVertexNormals)
        {
            if (normalPolicy == GltfExportNormalPolicy.DdmVotes)
            {
                DdmNeutralSceneAdapter.ApplyNativeNormalSmoothing(model, document, request.CancellationToken);
            }
            else if (normalPolicy == GltfExportNormalPolicy.Compatibility)
            {
                GltfNormalSmoother.SmoothNormals(model);
            }
        }

        var intermediate = new GltfDocument(model, document.SourceKind.ToString(), document.Name, GltfExportIntent.Interchange);
        var stem = request.OutputStem ?? document.Name;
        string outputPath;
        if (request.ProtectedSourcePaths.Count == 0)
        {
            outputPath = GltfExporter.Save(intermediate, request.OutputDirectory, stem, overwrite: true, request.CancellationToken);
        }
        else
        {
            outputPath = Path.GetFullPath(Path.Combine(request.OutputDirectory, stem + ".glb"));
            TransactionalOutputFile.WriteTransactionally(outputPath, request.ProtectedSourcePaths, temporary =>
            {
                using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                GltfExporter.Write(intermediate, stream, cancellationToken: request.CancellationToken);
            }, request.CancellationToken);
        }
        return new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = triangles,
            MaterialCount = model.LogicalMaterials.Count,
            TextureCount = model.LogicalTextures.Count
        };
    }

    /// <summary>Uses complete ordinary DDM/DFF snapshots while retaining every unrepresented game-specific graph.</summary>
    /// <param name="document">The retained original document; admission never removes clips or source extensions.</param>
    /// <param name="intent">The original Viewer or Interchange graph representation.</param>
    /// <param name="cancellationToken">Cancels neutral admission and graph construction.</param>
    /// <returns>The graph, submitted triangle count and explicit normal policy.</returns>
    /// <exception cref="OperationCanceledException">The request is canceled before graph construction completes.</exception>
    /// <exception cref="Exception">An admitted graph or the original compatibility writer fails unchanged.</exception>
    private static (ModelRoot? Model, int Triangles, GltfExportNormalPolicy NormalPolicy) BuildGenericModel(ModelDocument document,
        GltfExportIntent intent, CancellationToken cancellationToken)
    {
        if (DdmNeutralSceneAdapter.TryAdapt(document, out var neutral, out _, cancellationToken))
        {
            var graph = SceneGltfBuilder.Build(neutral, intent, cancellationToken);
            return (graph.Model, SceneValidation.CountSceneTriangles(neutral, cancellationToken), GltfExportNormalPolicy.DdmVotes);
        }

        if (document.SourceKind == ModelSourceKind.RenderWareDff &&
            DdmNeutralSceneAdapter.TryAdaptDffForExport(document, out var dff, out _, cancellationToken))
        {
            var graph = SceneGltfBuilder.Build(dff, intent, cancellationToken);
            return (graph.Model, SceneValidation.CountSceneTriangles(dff, cancellationToken), GltfExportNormalPolicy.PreparedDff);
        }

        // The document's own group states decide what is emitted. Without member groups every node,
        // mesh and skeleton is shown and the graph below is the one built before membership existed.
        var shown = ModelShownContent.FromDocument(document);
        var scene = new SceneBuilder();
        var inheritedPspTextureLevel = document.NativeMetadata.Any(metadata => metadata is PspProject8SkaterPortraitMetadata)
            ? PspProject8SkaterPortraitMetadata.InheritedTextureLevel : (uint?)null;
        var materials = document.Materials
            .Select(material => BuildMaterial(material, document.Textures, inheritedPspTextureLevel)).ToArray();
        var (skeletonJoints, skeletonRoots) = BuildSkeletonJointTrees(document.Skeletons);
        MarkNativePoseJoints(skeletonJoints, document.Animations);
        // Doctor Octopus's ribbon joints declare their camera-facing turn; their channels carry the baked facing.
        GltfSplineRibbonJointExtras.Apply(skeletonJoints, document);
        // Tracks go onto every joint tree; SceneBuilder writes only trees an instance reaches, so a
        // hidden skeleton's channels are not written (GltfVisibilityMembershipTests).
        ApplyAnimations(skeletonJoints, document.Animations);
        var (cameraSkeletons, cameraNames) =
            AddPerspectiveCameras(scene, skeletonJoints, document, shown);
        var totalTriangles = 0;

        var roots = document.Scenes.Count > 0
            ? document.Scenes.SelectMany(static s => s.RootNodeIndices).ToArray()
            : Enumerable.Range(0, document.Nodes.Count).ToArray();
        var visited = new HashSet<int>();
        foreach (var rootIndex in roots)
        {
            totalTriangles += AddNodeRecursive(scene, document, materials, skeletonJoints, shown, rootIndex,
                Matrix4x4.Identity, visited);
        }

        if (roots.Length == 0)
        {
            for (var i = 0; i < document.Nodes.Count; i++)
            {
                totalTriangles += AddNodeRecursive(scene, document, materials, skeletonJoints, shown, i,
                    Matrix4x4.Identity, visited);
            }
        }

        // Skeleton-only documents (no meshes) need explicit attachment of the joint
        // tree to the scene; AddSkinnedMesh would normally handle this. With no skin,
        // the synthetic root is the only way the joints (and their animation tracks)
        // make it into the output glTF. A skeleton only hidden meshes bind stays out.
        var shownSkeletonCount = Enumerable.Range(0, skeletonRoots.Length).Count(shown.IsSkeletonShown);
        if (totalTriangles == 0 && shownSkeletonCount > 0)
        {
            for (var i = 0; i < skeletonRoots.Length; i++)
            {
                // AddCamera already publishes this NodeBuilder armature. Do not
                // add a second empty scene instance for the same skeleton root.
                if (!cameraSkeletons.Contains(i) && shown.IsSkeletonShown(i))
                {
                    scene.AddNode(skeletonRoots[i]);
                }
            }
        }
        else if (totalTriangles == 0 && cameraSkeletons.Count == 0 &&
                 (document.Animations.Count == 0 || shown.HasMembers))
        {
            // With member groups, no triangles and no shown skeleton, every joint and mesh a clip could
            // address is hidden: refuse the document as an empty one is, as the Blender package writer does.
            return (null, 0, GltfExportNormalPolicy.Compatibility);
        }

        var model = scene.ToGltf2();
        for (var i = 0; i < cameraNames.Count && i < model.LogicalCameras.Count; i++)
        {
            model.LogicalCameras[i].Name = cameraNames[i];
        }

        ApplyMorphAnimations(model, document, shown);
        ApplyNativePoseAnimations(model, document, shown);
        ApplySceneExtras(model, document);
        return (model, totalTriangles, GltfExportNormalPolicy.Compatibility);
    }

    private static void MarkNativePoseJoints((NodeBuilder Node, Matrix4x4 InverseBindMatrix)[][] joints,
        IReadOnlyList<ModelAnimation> animations)
    {
        foreach (var animation in animations.Where(animation => animation.NativePspPose != null))
        {
            var index = animation.NativePspSkeletonIndex;
            if ((uint)index >= joints.Length || joints[index].Length != animation.NativePspPose!.BoneCount
                                             || animations.Count(other => other.Name == animation.Name) != 1)
            {
                throw new InvalidDataException("Native PSP export requires an exact rig and unique clip name.");
            }

            for (var bone = 0; bone < joints[index].Length; bone++)
            {
                joints[index][bone].Node.Extras = new JsonObject
                {
                    [NativeJointMarker] = new JsonArray(index, bone)
                };
            }
        }
    }

    private static void ApplyNativePoseAnimations(ModelRoot model, ModelDocument document, ModelShownContent shown)
    {
        // SceneBuilder may reorder nodes. Carry source slots through conversion;
        // never match joints by names (which need not be unique).
        var slots = new Dictionary<(int Skeleton, int Bone), int>();
        foreach (var node in model.LogicalNodes)
        {
            if (node.Extras is not JsonObject extras || extras[NativeJointMarker] is not JsonArray marker)
            {
                continue;
            }

            if (!slots.TryAdd((marker[0]!.GetValue<int>(), marker[1]!.GetValue<int>()), node.LogicalIndex))
            {
                throw new InvalidDataException("Native PSP export duplicated a joint slot.");
            }

            extras.Remove(NativeJointMarker);
            if (extras.Count == 0)
            {
                node.Extras = null;
            }
        }

        foreach (var animation in document.Animations)
        {
            // A pose of a skeleton only hidden meshes bind has no exported joints to address.
            if (animation.NativePspPose is not { } pose || !shown.IsSkeletonShown(animation.NativePspSkeletonIndex))
            {
                continue;
            }

            var nodes = Enumerable.Range(0, pose.BoneCount).Select(bone =>
                slots.TryGetValue((animation.NativePspSkeletonIndex, bone), out var index)
                    ? index
                    : throw new InvalidDataException("Native PSP joint was not exported.")).ToArray();
            var target = model.LogicalAnimations.SingleOrDefault(candidate => candidate.Name == animation.Name)
                         ?? throw new InvalidDataException("Native PSP animation was not exported.");
            var extras = target.Extras as JsonObject ?? new JsonObject();
            extras[PspNativePoseAnimation.MetadataKey] = pose.ToJson(nodes);
            extras["neversoftPortablePoseFidelity"] = "normalized_endpoint_approximation";
            target.Extras = extras;
        }
    }

    /// <summary>
    ///     Publishes morph-weight tracks. Unlike bone tracks these cannot be built
    ///     through SceneBuilder — the toolkit's node builder exposes no morph
    ///     property — so they are written onto the converted glTF, where the
    ///     weights sampler can address the mesh's targets directly.
    /// </summary>
    private static void ApplyMorphAnimations(ModelRoot model, ModelDocument document, ModelShownContent shown)
    {
        var morphing = document.Animations.Where(static a => a.MorphChannel != null).ToList();
        if (morphing.Count == 0)
        {
            return;
        }

        foreach (var animation in morphing)
        {
            var channel = animation.MorphChannel!;
            // A hidden mesh is not emitted; matching by name could bind its weights to another mesh.
            if ((uint)channel.MeshIndex >= (uint)document.Meshes.Count || !shown.IsMeshShown(channel.MeshIndex))
            {
                continue;
            }

            // SceneBuilder names the emitted node after the source mesh.
            var meshName = document.Meshes[channel.MeshIndex].Name;
            var node = model.LogicalNodes.FirstOrDefault(n =>
                n.Mesh != null && string.Equals(n.Mesh.Name, meshName, StringComparison.Ordinal));
            var primitives = node?.Mesh?.Primitives;
            var emitted = primitives is { Count: > 0 } ? primitives[0].MorphTargetsCount : 0;
            if (node?.Mesh == null || emitted != channel.TargetCount)
            {
                continue;
            }

            var keyframes = new Dictionary<float, SparseWeight8>(channel.KeyCount);
            for (var key = 0; key < channel.KeyCount; key++)
            {
                var weights = new float[channel.TargetCount];
                Array.Copy(channel.Weights, key * channel.TargetCount, weights, 0, channel.TargetCount);
                keyframes[channel.Times[key]] = SparseWeight8.Create(weights);
            }

            var gltfAnimation = model.LogicalAnimations
                                    .FirstOrDefault(a =>
                                        string.Equals(a.Name, animation.Name, StringComparison.Ordinal))
                                ?? model.CreateAnimation(animation.Name);
            gltfAnimation.CreateMorphChannel(node, keyframes, channel.TargetCount,
                linear: channel.Interpolation != ModelAnimationInterpolation.Step);
        }
    }

    private static (HashSet<int> Skeletons, List<string> Names) AddPerspectiveCameras(
        SceneBuilder scene,
        (NodeBuilder Node, Matrix4x4 InverseBindMatrix)[][] skeletonJoints,
        ModelDocument document,
        ModelShownContent shown)
    {
        var attachedSkeletons = new HashSet<int>();
        var names = new List<string>();
        foreach (var camera in document.PerspectiveCameras)
        {
            // A camera on a skeleton only hidden meshes bind would publish that skeleton and its tracks.
            if (!ModelPerspectiveCameraValidation.IsValid(document, camera) ||
                (uint)camera.SkeletonIndex >= (uint)skeletonJoints.Length ||
                !shown.IsSkeletonShown(camera.SkeletonIndex))
            {
                continue;
            }

            var joints = skeletonJoints[camera.SkeletonIndex];
            if ((uint)camera.BoneIndex >= (uint)joints.Length)
            {
                continue;
            }

            var builder = new CameraBuilder.Perspective(
                camera.AspectRatio,
                camera.VerticalFieldOfViewRadians,
                camera.ZNear,
                camera.ZFar)
            {
                Name = camera.Name
            };
            scene.AddCamera(builder, joints[camera.BoneIndex].Node);
            attachedSkeletons.Add(camera.SkeletonIndex);
            names.Add(camera.Name);
        }

        return (attachedSkeletons, names);
    }

    /// <summary>
    ///     Publishes the document's colour-pulse channel table as SCENE extras
    ///     (<c>neversoftColourPulseChannels</c>). Scene scope rather than
    ///     per-mesh: the table is shared by every pulsed mesh in the document,
    ///     and replicating a 60-pulse table across hundreds of level meshes
    ///     would add tens of megabytes of JSON.
    /// </summary>
    /// <summary>
    ///     Publishes document-scope render facts as SCENE extras: the
    ///     colour-pulse channel table and the PSX sky backdrop colour (the
    ///     engine's framebuffer clear — carried at scene scope because a
    ///     region can name one while owning no sky mesh to ride on).
    /// </summary>
    private static void ApplySceneExtras(ModelRoot model, ModelDocument document)
    {
        if (model.DefaultScene == null)
        {
            return;
        }

        var extras = new JsonObject();
        if (document.NativeSource is PsxNativeSource { ThpsPsxLevel: not null })
        {
            extras["neversoftPsxAffineTextures"] = true;
        }

        var backdrop = document.NativeMetadata.OfType<PsxSkyBackdropMetadata>().FirstOrDefault();
        if (backdrop != null)
        {
            extras["neversoftSkyBackdrop"] = backdrop.SkyColor;
        }

        var thps4Collision = document.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>()
            .Select(static metadata => NativeRenderMetadataJson.ToDictionary(metadata)).ToArray();
        if (thps4Collision.Length != 0)
        {
            extras["neversoftThps4Ps2Collision"] = JsonSerializer.SerializeToNode(
                thps4Collision, NativeRenderMetadataJsonContext.Default.NativeMetadataArray);
        }

        if (document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>()
                .FirstOrDefault(static metadata => metadata.HavokSpheres.Count > 0 || metadata.HavokCapsules.Count > 0) is { } overlay)
        {
            extras["neversoftCollisionOverlay"] = JsonSerializer.SerializeToNode(
                NativeRenderMetadataJson.ToDictionary(overlay), NativeRenderMetadataJsonContext.Default.NativeMetadata);
        }

        if (document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>().FirstOrDefault() is { } rwLevel)
        {
            extras["neversoftThps3Ps2Level"] = JsonSerializer.SerializeToNode(
                NativeRenderMetadataJson.ToDictionary(rwLevel), NativeRenderMetadataJsonContext.Default.NativeMetadata);
        }
        ApplyColourPulseTable(extras, document);
        ApplyLevelLights(extras, document);
        PspGeMipChainExport.WriteSceneExtras(extras, model, document);
        WiiGxCoverageMipExport.WriteSceneExtras(extras, model, document);
        if (document.NativeMetadata.OfType<DhjWiiStartupLightMetadata>().FirstOrDefault() is { } startupLight)
        {
            extras[DhjWiiStartupLightMetadata.SceneKey] = JsonSerializer.SerializeToNode(
                startupLight.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata);
        }
        WiiGxOverlayExport.ResolveGlbTextures(model, document);
        WiiGxFourLayerExport.ResolveGlbTextures(model, document);
        WiiGxIndirectExport.ResolveGlbTextures(model, document);
        if (extras.Count > 0)
        {
            model.DefaultScene.Extras = extras;
        }
    }

    /// <summary>
    ///     Publishes the zone's authored levellight nodes as SCENE extras
    ///     (<c>neversoftLevelLights</c>): position (export space), colour,
    ///     radii, exclusion flags, and the TOD/story gates. Data-only —
    ///     authored brightness is a runtime placeholder (the TOD scripts own
    ///     the live values), so consumers decide how to light with these.
    /// </summary>
    private static void ApplyLevelLights(
        JsonObject extras, ModelDocument document)
    {
        var metadata = document.NativeMetadata
            .OfType<Ps2WorldzoneLevelLightsMetadata>().FirstOrDefault();
        if (metadata == null || metadata.Lights.Count == 0)
        {
            return;
        }

        var lights = new JsonArray();
        foreach (var light in metadata.Lights)
        {
            var entry = new JsonObject
            {
                ["name"] = QbKey.QbKey.TryResolve(light.NameChecksum) ?? $"0x{light.NameChecksum:X8}",
                ["position"] = new JsonArray(
                    light.Position.X, light.Position.Y, light.Position.Z),
                ["color"] = new JsonArray(
                    light.ColorR, light.ColorG, light.ColorB),
                ["brightness"] = light.Brightness,
                ["innerRadius"] = light.InnerRadius,
                ["outerRadius"] = light.OuterRadius
            };
            if (light.ExcludeLevel)
            {
                entry["excludeLevel"] = true;
            }

            if (light.ExcludeSkater)
            {
                entry["excludeSkater"] = true;
            }

            if (light.CreatedFromTod != 0)
            {
                entry["todGroup"] = QbKey.QbKey.TryResolve(light.CreatedFromTod)
                                    ?? $"0x{light.CreatedFromTod:X8}";
            }

            if (light.CreatedFromVariable != 0)
            {
                entry["storyState"] = QbKey.QbKey.TryResolve(light.CreatedFromVariable)
                                      ?? $"0x{light.CreatedFromVariable:X8}";
            }

            lights.Add((JsonNode)entry);
        }

        extras["neversoftLevelLights"] = lights;
    }

    private static void ApplyColourPulseTable(
        JsonObject extras, ModelDocument document)
    {
        var table = document.NativeMetadata.OfType<PsxColourPulseTableMetadata>().FirstOrDefault();
        if (table == null || table.Channels.Count == 0)
        {
            return;
        }

        var channels = new JsonArray();
        foreach (var channel in table.Channels)
        {
            // Everything goes in as float. SharpGLTF serializes extras through a
            // source-generated resolver that has no JsonTypeInfo for a boxed
            // System.Int32, so JsonArray.Add(int) throws at write time — only the
            // params-of-JsonNode constructor path is safe.
            // Everything goes in as float. SharpGLTF serializes extras through a
            // source-generated resolver that has no JsonTypeInfo for a boxed
            // System.Int32, so JsonArray.Add(int) throws at write time.
            var keys = new JsonArray();
            var portable = new JsonArray();
            var intervalNodes = new JsonNode?[channel.Intervals.Count];
            for (var i = 0; i < channel.PacketKeys.Count; i++)
            {
                var packetKey = channel.PacketKeys[i];
                var portableKey = channel.PortableKeys[i];
                keys.Add((JsonNode)new JsonArray(
                    packetKey.X, packetKey.Y, packetKey.Z, packetKey.W));
                portable.Add((JsonNode)new JsonArray(
                    portableKey.X, portableKey.Y, portableKey.Z, portableKey.W));
                intervalNodes[i] = JsonValue.Create((float)channel.Intervals[i]);
            }

            var intervals = new JsonArray(intervalNodes);

            channels.Add((JsonNode)new JsonObject
            {
                ["keys"] = keys,
                ["portableKeys"] = portable,
                ["intervals"] = intervals,
                ["keyIndex"] = (float)channel.InitialKeyIndex,
                ["accumulator"] = (float)channel.InitialAccumulator,
                // True for a v6 channel: the viewer lerps its portable keys in
                // the display domain (ModelColourPulseChannel.InterpolatePortable).
                ["portableDisplayInterpolation"] = channel.PortableDisplayInterpolation
            });
        }

        extras["neversoftColourPulseChannels"] = channels;
    }

    private static void ApplyAnimations(
        (NodeBuilder Node, Matrix4x4 InverseBindMatrix)[][] skeletonJoints,
        IReadOnlyList<ModelAnimation> animations)
    {
        foreach (var animation in animations)
        {
            foreach (var channel in animation.Channels)
            {
                if ((uint)channel.SkeletonIndex >= (uint)skeletonJoints.Length)
                {
                    continue;
                }

                var joints = skeletonJoints[channel.SkeletonIndex];
                if ((uint)channel.BoneIndex >= (uint)joints.Length)
                {
                    continue;
                }

                var node = joints[channel.BoneIndex].Node;
                ApplyAnimationChannel(node, animation.Name, GltfWholeFrameHold.Close(channel, animation.WholeFrames));
            }
        }
    }

    private static void ApplyAnimationChannel(NodeBuilder node, string animationName, ModelAnimationChannel channel)
    {
        var keyCount = channel.KeyCount;
        if (keyCount == 0)
        {
            return;
        }

        var isLinear = channel.Interpolation != ModelAnimationInterpolation.Step;

        switch (channel.Property)
        {
            case ModelAnimationProperty.Rotation:
                {
                    var curve = node.UseRotation(animationName);
                    for (var i = 0; i < keyCount; i++)
                    {
                        var offset = i * 4;
                        curve.SetPoint(channel.Times[i],
                            new Quaternion(
                                channel.Values[offset],
                                channel.Values[offset + 1],
                                channel.Values[offset + 2],
                                channel.Values[offset + 3]),
                            isLinear);
                    }

                    break;
                }
            case ModelAnimationProperty.Translation:
                {
                    var curve = node.UseTranslation(animationName);
                    for (var i = 0; i < keyCount; i++)
                    {
                        var offset = i * 3;
                        curve.SetPoint(channel.Times[i],
                            new Vector3(
                                channel.Values[offset],
                                channel.Values[offset + 1],
                                channel.Values[offset + 2]),
                            isLinear);
                    }

                    break;
                }
            case ModelAnimationProperty.Scale:
                {
                    var curve = node.UseScale(animationName);
                    for (var i = 0; i < keyCount; i++)
                    {
                        var offset = i * 3;
                        curve.SetPoint(channel.Times[i],
                            new Vector3(
                                channel.Values[offset],
                                channel.Values[offset + 1],
                                channel.Values[offset + 2]),
                            isLinear);
                    }

                    break;
                }
        }
    }

    private static ((NodeBuilder Node, Matrix4x4 InverseBindMatrix)[][] Joints, NodeBuilder[] SyntheticRoots)
        BuildSkeletonJointTrees(List<ModelSkeleton> skeletons)
    {
        var joints = new (NodeBuilder, Matrix4x4)[skeletons.Count][];
        var roots = new NodeBuilder[skeletons.Count];
        for (var skeletonIndex = 0; skeletonIndex < skeletons.Count; skeletonIndex++)
        {
            var skeleton = skeletons[skeletonIndex];
            var nodes = new NodeBuilder?[skeleton.Bones.Count];
            var skeletonJoints = new (NodeBuilder, Matrix4x4)[skeleton.Bones.Count];
            // SharpGLTF's SkinnedTransformer requires all joints share a single
            // root in the scene graph. PSX skeletons can have several bones with
            // parentIndex == -1, so hang every orphan from a synthetic root
            // NodeBuilder. RW DFF / PS2 Scene skeletons have a single root and
            // are unaffected (the synthetic root just becomes their parent).
            var syntheticRoot = new NodeBuilder($"{skeleton.Name}_root");
            AssignSkeletonBindTransform(syntheticRoot, skeleton.RootTransform);

            // Iterate parents-before-children — PSX character skeletons can
            // reference parent indices LARGER than the child's own (e.g.
            // hawk2.psx's HIER chunk has bone 1 → parent 2 → parent 3 → root),
            // which would otherwise silently re-parent the descendants to the
            // synthetic root and collapse the hierarchy.
            foreach (var i in TopologicalOrder(skeleton.Bones))
            {
                var bone = skeleton.Bones[i];
                var name = string.IsNullOrEmpty(bone.Name) ? $"bone_{i}" : bone.Name;
                var parent = bone.ParentIndex >= 0
                             && bone.ParentIndex < skeleton.Bones.Count
                             && bone.ParentIndex != i
                    ? nodes[bone.ParentIndex]
                    : null;
                var node = (parent ?? syntheticRoot).CreateNode(name);
                nodes[i] = node;
                AssignSkeletonBindTransform(node, bone.LocalTransform);
                skeletonJoints[i] = (node, bone.InverseBindMatrix);
            }

            joints[skeletonIndex] = skeletonJoints;
            roots[skeletonIndex] = syntheticRoot;
        }

        return (joints, roots);
    }

    private static void AssignSkeletonBindTransform(NodeBuilder node, Matrix4x4 transform)
    {
        if (Matrix4x4.Invert(transform, out _))
        {
            // Preserve the existing matrix path for ordinary invertible binds.
            node.LocalMatrix = transform;
            return;
        }

        // SharpGLTF's matrix setter requires invertibility, while its explicit
        // TRS setter supports authored zero scale. Permit only a finite affine
        // transform whose normalized TRS reproduces the supplied matrix; do not
        // replace collapsed axes with epsilon or discard shear to make it fit.
        if (!ModelTransformDecomposition.TryDecomposeFiniteAffine(
                transform, out var scale, out var rotation, out var translation))
        {
            throw new InvalidDataException(
                $"Skeleton node '{node.Name}' has a singular bind transform that cannot be represented by finite affine TRS without loss.");
        }

        node.LocalTransform = new AffineTransform(scale, rotation, translation);
    }

    /// <summary>
    ///     Yields bone indices in parents-before-children order. Bones with
    ///     no in-list parent (root or self-parent) come first; their children
    ///     follow once the parent has been emitted. Cycles or unresolvable
    ///     references are appended at the end so every bone still appears
    ///     exactly once (they hang from the synthetic root in that case).
    /// </summary>
    private static List<int> TopologicalOrder(List<ModelBone> bones)
    {
        var count = bones.Count;
        var emitted = new bool[count];
        var order = new List<int>(count);

        var queue = new Queue<int>(EnumerateRoots(bones));
        while (queue.Count > 0)
        {
            var i = queue.Dequeue();
            if (emitted[i])
            {
                continue;
            }

            emitted[i] = true;
            order.Add(i);
            EnqueueChildren(bones, emitted, queue, i);
        }

        // Cycle survivors: any bone whose ancestor chain doesn't terminate at
        // a root falls through here and is treated as an orphan.
        for (var i = 0; i < count; i++)
        {
            if (!emitted[i])
            {
                order.Add(i);
            }
        }

        return order;
    }

    private static IEnumerable<int> EnumerateRoots(List<ModelBone> bones)
    {
        var count = bones.Count;
        for (var i = 0; i < count; i++)
        {
            var p = bones[i].ParentIndex;
            if (p < 0 || p >= count || p == i)
            {
                yield return i;
            }
        }
    }

    private static void EnqueueChildren(
        List<ModelBone> bones, bool[] emitted, Queue<int> queue, int parent)
    {
        for (var c = 0; c < bones.Count; c++)
        {
            if (!emitted[c] && bones[c].ParentIndex == parent && c != parent)
            {
                queue.Enqueue(c);
            }
        }
    }

    private static int AddNodeRecursive(
        SceneBuilder scene,
        ModelDocument document,
        IReadOnlyList<MaterialBuilder> materials,
        IReadOnlyList<(NodeBuilder Node, Matrix4x4 InverseBindMatrix)[]> skeletonJoints,
        ModelShownContent shown,
        int nodeIndex,
        Matrix4x4 parentTransform,
        HashSet<int> visited)
    {
        if ((uint)nodeIndex >= (uint)document.Nodes.Count || !visited.Add(nodeIndex))
        {
            return 0;
        }

        var node = document.Nodes[nodeIndex];
        var worldTransform = node.Transform * parentTransform;
        var totalTriangles = 0;

        // A hidden node's mesh is left out; its children are still visited, because a listed child
        // keeps its own state under a hidden parent.
        if (node.MeshIndex.HasValue && shown.IsNodeShown(nodeIndex))
        {
            var meshIndex = node.MeshIndex!.Value;
            if ((uint)meshIndex < (uint)document.Meshes.Count)
            {
                var modelMesh = document.Meshes[meshIndex];
                totalTriangles += IsSkinnedMesh(modelMesh)
                    ? AddSkinnedMesh(scene, modelMesh, materials, skeletonJoints)
                    : AddRigidMesh(scene, modelMesh, materials,
                        ComposeDrawOrderSeparation(modelMesh, worldTransform));
            }
        }

        foreach (var childIndex in node.ChildNodeIndices)
        {
            totalTriangles += AddNodeRecursive(scene, document, materials, skeletonJoints, shown, childIndex,
                worldTransform, visited);
        }

        return totalTriangles;
    }

    private static bool IsSkinnedMesh(ModelMesh mesh)
    {
        return mesh.Primitives.Any(static primitive => primitive.Skin is not null);
    }

    /// <summary>
    ///     Composes the draw-order separation vector (BlendOffset) into the
    ///     transform the GLB consumes, for meshes publishing
    ///     <see cref="IMeshDrawOrderExtras" /> with a non-zero offset. The
    ///     offset is mesh-local and applied BEFORE the node transform —
    ///     exactly Blender's object-level application
    ///     (import_package.py <c>_apply_worldzone_blend_offset</c>:
    ///     <c>matrix_world.to_3x3() @ local</c>). renderOrder metadata alone
    ///     only resolves the SAME polygon re-submitted; 84.5% of PSX overlay
    ///     pairs are DIFFERENT polygons on a shared plane whose interpolated
    ///     depths dither under LEQUAL, so the GLB needs the rigid separation
    ///     too (2026-08-03). Deliberately composed HERE and not into
    ///     <c>ModelNode.Transform</c>: the .blend manifest serializes the node
    ///     transform and the importer adds BlendOffset again — composing
    ///     upstream would double-apply it and break the importer's documented
    ///     re-zero-to-authored contract. Mesh vertex data stays authored in
    ///     both outputs.
    /// </summary>
    private static Matrix4x4 ComposeDrawOrderSeparation(ModelMesh modelMesh, Matrix4x4 worldTransform)
    {
        var drawOrder = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<IMeshDrawOrderExtras>()
            .FirstOrDefault(static metadata =>
                metadata.DrawIndex >= 0 && SeparationOf(metadata).LengthSquared() > 1e-12f);
        return drawOrder == null
            ? worldTransform
            : Matrix4x4.CreateTranslation(SeparationOf(drawOrder)) * worldTransform;
    }

    private static Vector3 SeparationOf(IMeshDrawOrderExtras metadata)
    {
        return new Vector3(metadata.BlendOffsetX, metadata.BlendOffsetY, metadata.BlendOffsetZ);
    }

    private static int AddRigidMesh(
        SceneBuilder scene,
        ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials,
        Matrix4x4 worldTransform)
    {
        if (!modelMesh.Primitives.Exists(static p => p.WiiFourLayerUvs is not null || p.WiiGxBasis is not null))
        {
            return AddStandardRigidMesh(scene, modelMesh, materials, worldTransform);
        }

        var triangles = 0;
        foreach (var run in RigidUvLayout.GetRuns(modelMesh))
        {
            if (run.Primitives[0].WiiGxBasis is not null)
            {
                triangles += run.Primitives[0].SecondaryTexCoords is null
                    ? AddCustomColorRigidMesh<WiiGxBasisVertex<VertexColor1Texture1>>(scene, run, materials, worldTransform,
                        static (p, i) => new(p, i), psxVertexCarriers: false)
                    : AddCustomColorRigidMesh<WiiGxBasisVertex<VertexColor1Texture2>>(scene, run, materials, worldTransform,
                        static (p, i) => new(p, i), psxVertexCarriers: false);
                continue;
            }
            triangles += run.Primitives[0].WiiFourLayerUvs is null
                ? AddStandardRigidMesh(scene, run, materials, worldTransform)
                : AddCustomColorRigidMesh<WiiFourLayerVertex>(scene, run, materials, worldTransform,
                    static (p, i) => new(p, i), psxVertexCarriers: false);
        }
        return triangles;
    }

    private static int AddStandardRigidMesh(SceneBuilder scene, ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials, Matrix4x4 worldTransform)
    {
        if (HasTextureWibble(modelMesh))
        {
            return AddPsxAnimatedRigidMesh(scene, modelMesh, materials, worldTransform);
        }

        if (HasPsxPacketColor(modelMesh) || HasOutOfRangeVertexColor(modelMesh) || HasColourPulse(modelMesh))
        {
            var triangles = 0;
            foreach (var run in RigidUvLayout.GetRuns(modelMesh))
            {
                triangles += run.Primitives[0].SecondaryTexCoords is null
                    ? AddCustomColorRigidMesh<PsxOverbrightVertexColor1Texture1>(scene, run, materials, worldTransform,
                        static (p, i) => new(p.Vertices[i]))
                    : AddCustomColorRigidMesh<PsxOverbrightVertexColor1Texture2>(scene, run, materials, worldTransform,
                        static (p, i) => new(p.Vertices[i], p.SecondaryTexCoords![i]));
            }
            return triangles;
        }

        if (!modelMesh.Primitives.Exists(static primitive => primitive.SecondaryTexCoords is not null))
            return AddOrdinaryRigidMesh<HighPrecisionVertexColor1Texture1>(scene, modelMesh, materials, worldTransform);

        // SharpGLTF chooses a vertex layout per mesh builder. Valid BSP worlds declare one
        // consistent layout; salvaged primitives can have only UV0. Keep those adjacent runs
        // separate so no primitive gains a fictitious second set or loses its source order.
        var total = 0;
        foreach (var run in RigidUvLayout.GetRuns(modelMesh))
        {
            total += run.Primitives[0].SecondaryTexCoords is null
                ? AddOrdinaryRigidMesh<HighPrecisionVertexColor1Texture1>(scene, run, materials, worldTransform)
                : AddOrdinaryRigidMesh<HighPrecisionVertexColor1Texture2>(scene, run, materials, worldTransform);
        }
        return total;
    }

    private static int AddOrdinaryRigidMesh<TMaterial>(SceneBuilder scene, ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials, Matrix4x4 worldTransform) where TMaterial : struct, IVertexMaterial
    {
        var mesh = new MeshBuilder<VertexPositionNormal, TMaterial, VertexEmpty>(modelMesh.Name);
        var totalTriangles = 0;
        foreach (var primitive in modelMesh.Primitives)
        {
            var material = ResolveMaterial(primitive, materials);
            var prim = mesh.UsePrimitive(material);
            totalTriangles += AddTriangles(prim, primitive);
        }

        AddMorphTargets(mesh, modelMesh);
        ApplyMeshExtras(mesh, modelMesh);
        scene.AddRigidMesh(mesh, worldTransform);
        return totalTriangles;
    }

    /// <summary>
    ///     Publish the mesh's render facts into glTF mesh extras. Draw order:
    ///     the source hardware (PS1 ordering table, PS2 GS, DDM decal ranks)
    ///     resolves coplanar layer stacks by submission order; vertices export
    ///     at authored positions, so viewers need this to composite passes in
    ///     engine order (the in-app three.js viewer maps neversoftDrawIndex to
    ///     Object3D.renderOrder, which with LEQUAL depth testing reproduces
    ///     submission-order semantics exactly). Sky: PSX sky domes tag
    ///     <c>neversoftSky</c> so the viewer draws them first with no depth
    ///     writes and keeps them out of framing/ground queries. Billboards:
    ///     PSX sprite-vertex quads tag <c>neversoftAxialBillboard</c> (+ axis
    ///     and anchor, mesh-local glTF units) so the viewer can spin the baked
    ///     quad about its authored axis toward the camera each frame.
    /// </summary>
    private static void ApplyMeshExtras(
        BaseBuilder mesh,
        ModelMesh modelMesh,
        bool psxVertexCarriers = false)
    {
        var drawOrder = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<IMeshDrawOrderExtras>()
            .FirstOrDefault(static metadata => metadata.DrawIndex >= 0);
        var sky = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxSkyRenderMetadata>()
            .FirstOrDefault();
        var billboard = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxAxialBillboardMetadata>()
            .FirstOrDefault();
        var colourPulse = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxColourPulseMetadata>()
            .FirstOrDefault();
        var semiLift = modelMesh.Primitives
            .SelectMany(static primitive => primitive.NativeMetadata)
            .OfType<PsxSemiTransparentLiftMetadata>()
            .FirstOrDefault();
        var collisionGroups = BuildCollisionGroups(modelMesh);
        var orderingFace = modelMesh.NativeMetadata.OfType<PsxParkOrderingFace>().FirstOrDefault();
        var havokShape = modelMesh.NativeMetadata.FirstOrDefault(static metadata =>
            metadata is HavokCylinderMetadata or HavokSphereMetadata or HavokCapsuleMetadata);
        var bellBillboard = modelMesh.Primitives is [var draw]
            ? draw.NativeMetadata.OfType<ProvingGroundBellBillboardMetadata>().SingleOrDefault()
            : null;
        if (drawOrder == null && sky == null && billboard == null && colourPulse == null &&
            semiLift == null && collisionGroups == null && orderingFace == null && havokShape == null &&
            bellBillboard == null && !psxVertexCarriers)
        {
            return;
        }

        var extras = new JsonObject();
        if (bellBillboard is not null)
        {
            extras["neversoftProvingGroundBellBillboardPivot"] =
                new JsonArray(bellBillboard.Pivot.X, bellBillboard.Pivot.Y, bellBillboard.Pivot.Z);
        }
        if (orderingFace != null)
        {
            extras["neversoftPsxOrderingFace"] = JsonSerializer.SerializeToNode(
                NativeRenderMetadataJson.ToDictionary(orderingFace), NativeRenderMetadataJsonContext.Default.NativeMetadata);
        }

        if (drawOrder != null)
        {
            extras["neversoftDrawIndex"] = drawOrder.DrawIndex;
            extras["neversoftPassIndex"] = drawOrder.PassIndex;
            extras["neversoftOverlapGroup"] = drawOrder.OverlapGroup;
        }

        if (semiLift != null)
        {
            // Informational only: the lift is already baked into the vertex
            // positions. Recorded so a GLB→PSX importer can subtract it; no
            // viewer or importer consumes it (see PsxSemiTransparentLiftMetadata).
            extras["neversoftSemiTransparentLiftSteps"] = semiLift.Steps;
            extras["neversoftSemiTransparentLiftDirection"] = new JsonArray(
                semiLift.DirectionX, semiLift.DirectionY, semiLift.DirectionZ);
        }

        if (sky != null)
        {
            extras["neversoftSky"] = true;
            extras["neversoftSkyLayer"] = sky.LayerIndex;
            if (sky.SkyColor is { } skyColor)
            {
                extras["neversoftSkyColor"] = skyColor;
            }
        }

        if (billboard != null)
        {
            extras["neversoftAxialBillboard"] = true;
            extras["neversoftBillboardAxis"] = new JsonArray(
                billboard.AxisX, billboard.AxisY, billboard.AxisZ);
            extras["neversoftBillboardAnchor"] = new JsonArray(
                billboard.AnchorX, billboard.AnchorY, billboard.AnchorZ);
        }

        if (colourPulse != null)
        {
            extras["neversoftColourPulse"] = true;
        }

        if (collisionGroups != null)
        {
            extras["neversoftCollisionGroups"] = collisionGroups;
        }

        if (havokShape != null)
        {
            var key = havokShape switch
            {
                HavokCylinderMetadata => "neversoftHavokCylinder",
                HavokSphereMetadata => "neversoftHavokSphere",
                _ => "neversoftHavokCapsule"
            };
            extras[key] = JsonSerializer.SerializeToNode(
                NativeRenderMetadataJson.ToDictionary(havokShape), NativeRenderMetadataJsonContext.Default.NativeMetadata);
        }

        if (psxVertexCarriers)
        {
            extras["neversoftPsxVertexCarriers"] = 1;
        }

        mesh.Extras = extras;
    }

    /// <summary>
    ///     Preserves the classification boundaries of PSX/RW/N64 inline collision
    ///     primitives. Both collision writers intentionally use one overlay
    ///     material, and <see cref="MeshBuilder{TMaterial,TvG,TMaterial,TvS}.UsePrimitive" />
    ///     consequently coalesces every classification into one glTF primitive.
    ///     These ordered, zero-based ranges address that merged triangle stream.
    /// </summary>
    private static JsonArray? BuildCollisionGroups(ModelMesh modelMesh)
    {
        JsonArray? groups = null;
        var triangleStart = 0;
        foreach (var primitive in modelMesh.Primitives)
        {
            var triangleCount = primitive.TriangleCount;
            var psx = primitive.NativeMetadata
                .OfType<PsxCollisionFlagsRenderMetadata>()
                .FirstOrDefault();
            var rw = primitive.NativeMetadata
                .OfType<RwBspCollisionFlagsRenderMetadata>()
                .FirstOrDefault();
            var n64 = primitive.NativeMetadata
                .OfType<N64CollisionTriggerRenderMetadata>()
                .FirstOrDefault();

            if (psx != null || rw != null || n64 != null)
            {
                var group = new JsonObject
                {
                    ["triangleStart"] = triangleStart,
                    ["triangleCount"] = triangleCount
                };
                if (n64 != null)
                {
                    // Unlike the PSX/RW records, only the two-bit function
                    // class has a proven cross-platform interpretation. Keep
                    // the complete N64 word so consumers need not infer names
                    // for the remaining collision/trigger classifications.
                    group["rawFlags"] = (long)n64.RawFlags;
                    group["collisionTriggerFlags"] = (int)n64.CollisionTriggerFlags;
                    group["renderFlags"] = (int)n64.FaceFlags;
                    group["loaderInvisible"] = n64.LoaderInvisible;
                }
                else
                {
                    group["collisionFlags"] = (int)(psx?.CollisionFlags ?? rw!.CollisionFlags);
                }

                if (psx != null)
                {
                    group["loaderInvisible"] = psx.LoaderInvisible;
                    // PsxCollisionClassifier owns the class table; viewers
                    // colour the range without re-deriving engine rules.
                    group["collisionDialect"] = PsxCollisionClassifier.Name(psx.Dialect);
                    group["collisionClass"] = PsxCollisionClassifier.Name(psx.Class);
                    group["collisionColor"] = PsxCollisionClassifier.ColourHex(psx.Class);
                }

                groups ??= [];
                groups.Add((JsonNode)group);
            }

            triangleStart += triangleCount;
        }

        return groups;
    }

    private static int AddSkinnedMesh(
        SceneBuilder scene,
        ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials,
        IReadOnlyList<(NodeBuilder Node, Matrix4x4 InverseBindMatrix)[]> skeletonJoints)
    {
        var triangles = 0;
        foreach (var group in GltfSkinGroups.Create(modelMesh, skeletonJoints))
        {
            foreach (var layout in RigidUvLayout.GetRuns(group.Mesh))
                triangles += AddSkinGroup(scene, layout, materials, group.Joints);
        }
        return triangles;
    }

    private static int AddSkinGroup(SceneBuilder scene, ModelMesh modelMesh, IReadOnlyList<MaterialBuilder> materials,
        (NodeBuilder Node, Matrix4x4 InverseBindMatrix)[] joints)
    {
        var hasSecondary = modelMesh.Primitives[0].SecondaryTexCoords is not null;
        if (HasTextureWibble(modelMesh))
        {
            if (hasSecondary)
                throw new InvalidDataException($"Mesh '{modelMesh.Name}' assigns both PS1 wibble and source UVs to TEXCOORD_1.");

            return Write<PsxAnimatedVertexColor1Texture1>(static (p, i) => new(p.Vertices[i]), true);
        }
        if (HasPsxPacketColor(modelMesh) || HasOutOfRangeVertexColor(modelMesh) || HasColourPulse(modelMesh))
        {
            return hasSecondary
                ? Write<PsxOverbrightVertexColor1Texture2>(static (p, i) => new(p.Vertices[i], p.SecondaryTexCoords![i]), true)
                : Write<PsxOverbrightVertexColor1Texture1>(static (p, i) => new(p.Vertices[i]), true);
        }

        return hasSecondary
            ? Write<HighPrecisionVertexColor1Texture2>(RigidUvLayout.MakeMaterial<HighPrecisionVertexColor1Texture2>)
            : Write<HighPrecisionVertexColor1Texture1>(RigidUvLayout.MakeMaterial<HighPrecisionVertexColor1Texture1>);

        int Write<TMaterial>(Func<ModelPrimitive, int, TMaterial> makeMaterial, bool psxCarriers = false)
            where TMaterial : struct, IVertexMaterial
        {
            var mesh = new GltfSkinnedMeshBuilder<TMaterial>(modelMesh.Name);
            var triangles = 0;
            foreach (var primitive in modelMesh.Primitives)
            {
                var target = mesh.UsePrimitive(ResolveMaterial(primitive, materials));
                ValidateCompleteTriangleIndices(primitive);
                triangles += GltfSkinnedTriangles.Add(mesh, target, primitive, makeMaterial);
            }
            if (psxCarriers)
                ApplyMeshExtras(mesh, modelMesh, true);
            if (triangles > 0)
                scene.AddSkinnedMesh(mesh, joints);
            return triangles;
        }
    }

    private static int AddPsxAnimatedRigidMesh(
        SceneBuilder scene,
        ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials,
        Matrix4x4 worldTransform)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, PsxAnimatedVertexColor1Texture1, VertexEmpty>(
            modelMesh.Name);
        var totalTriangles = 0;
        foreach (var primitive in modelMesh.Primitives)
        {
            var material = ResolveMaterial(primitive, materials);
            var prim = mesh.UsePrimitive(material);
            totalTriangles += AddPsxAnimatedTriangles(prim, primitive);
        }

        // Wibbled sprite/overlay meshes still carry billboard/draw-order
        // metadata (THPS2 skny's sprite trees animate their bark texture).
        ApplyMeshExtras(mesh, modelMesh, true);
        scene.AddRigidMesh(mesh, worldTransform);
        return totalTriangles;
    }

    private static int AddCustomColorRigidMesh<TMaterial>(
        SceneBuilder scene,
        ModelMesh modelMesh,
        IReadOnlyList<MaterialBuilder> materials,
        Matrix4x4 worldTransform,
        Func<ModelPrimitive, int, TMaterial> makeMaterial, bool psxVertexCarriers = true) where TMaterial : struct, IVertexMaterial
    {
        var mesh = new MeshBuilder<VertexPositionNormal, TMaterial, VertexEmpty>(modelMesh.Name);
        var totalTriangles = 0;
        foreach (var primitive in modelMesh.Primitives)
        {
            var material = ResolveMaterial(primitive, materials);
            var prim = mesh.UsePrimitive(material);
            totalTriangles += AddTriangles(prim, primitive, (p, i) =>
            {
                var vertex = p.Vertices[i];
                return new(new VertexPositionNormal(vertex.Position, vertex.Normal), makeMaterial(p, i));
            });
        }

        ApplyMeshExtras(mesh, modelMesh, psxVertexCarriers);
        scene.AddRigidMesh(mesh, worldTransform);
        return totalTriangles;
    }

    private static bool HasOutOfRangeVertexColor(ModelMesh mesh)
    {
        return mesh.Primitives.Any(static primitive =>
            primitive.Vertices.Any(static vertex =>
                vertex.Color.X is < 0f or > 1f ||
                vertex.Color.Y is < 0f or > 1f ||
                vertex.Color.Z is < 0f or > 1f ||
                vertex.Color.W is < 0f or > 1f));
    }

    private static bool HasPsxPacketColor(ModelMesh mesh)
    {
        return mesh.Primitives.Any(static primitive =>
            primitive.Vertices.Any(static vertex => vertex.PsxPacketColor.HasValue));
    }

    private static bool HasTextureWibble(ModelMesh mesh)
    {
        return mesh.Primitives.Any(static primitive =>
            primitive.Vertices.Any(static vertex => vertex.TextureWibble.HasValue));
    }

    /// <summary>
    ///     A pulsed mesh must reach a vertex struct that carries COLOR_1,
    ///     because that is where the per-vertex channel index rides. v6 files
    ///     emit no PS1 packet, so without this they would fall through to the
    ///     plain struct and lose the lane entirely.
    /// </summary>
    private static bool HasColourPulse(ModelMesh mesh)
    {
        return mesh.Primitives.Any(static primitive =>
            primitive.Vertices.Any(static vertex => vertex.ColourPulseChannel > 0));
    }

    private static MaterialBuilder ResolveMaterial(ModelPrimitive primitive, IReadOnlyList<MaterialBuilder> materials)
    {
        return primitive.MaterialIndex >= 0 && primitive.MaterialIndex < materials.Count
            ? materials[primitive.MaterialIndex]
            : new MaterialBuilder("default").WithUnlitShader().WithDoubleSide(true);
    }

    private static MaterialBuilder BuildMaterial(RenderMaterial material, List<ModelTexture> textures,
        uint? inheritedPspTextureLevel)
    {
        var wiiCoverage = material.NativeMetadata.OfType<NgcWiiCoverageRenderMetadata>().FirstOrDefault();
        var wiiOverlay = material.NativeMetadata.OfType<NgcWiiOverlayRenderMetadata>().FirstOrDefault();
        var pspMaterial = material.NativeMetadata.OfType<PspGeMaterialRenderMetadata>().FirstOrDefault();
        if (material.TextureIndex is { } nativeIndex && (uint)nativeIndex < textures.Count
                                                     && textures[nativeIndex].NativePspMipLevels != null)
        {
            PspGeMipChainExport.Validate(textures[nativeIndex]);
        }

        var builder = new MaterialBuilder(material.Name).WithDoubleSide(material.DoubleSided);
        GltfMaterialColorFactor.Apply(builder, material.BaseColor);

        if (material.Unlit)
        {
            builder.WithUnlitShader();
        }
        else
        {
            // glTF defaults metallicFactor to 1.0, which renders these
            // fixed-function game surfaces as rough metal — glossy in ways the
            // console never was. Lit materials are plain diffuse.
            builder.WithMetallicRoughness(0f, 1f);
        }

        if (material.TextureIndex is { } textureIndex &&
            (uint)textureIndex < (uint)textures.Count &&
            textures[textureIndex].PngBytes is { Length: > 0 } pngBytes)
        {
            var gltfPngBytes = ProcessTextureForPortableGltf(material, pngBytes);
            if (textures[textureIndex].NativePspMipLevels != null
                && !gltfPngBytes.AsSpan().SequenceEqual(pngBytes))
            {
                throw new InvalidDataException(
                    "Native PSP authored mips cannot replace a transformed portable base image.");
            }
            if (wiiCoverage is { MipLevels.Count: > 1 } && !gltfPngBytes.AsSpan().SequenceEqual(pngBytes))
            {
                throw new InvalidDataException("Wii authored mips cannot replace a transformed portable base image.");
            }

            builder.WithChannelImage(KnownChannel.BaseColor, new MemoryImage(gltfPngBytes));
            PspGeMipChainExport.WriteMaterialExtras(builder, textures[textureIndex], textureIndex,
                pspMaterial, inheritedPspTextureLevel);

            var channel = builder.GetChannel(KnownChannel.BaseColor);
            var wrapS = ToTextureWrapMode(textures[textureIndex].WrapU);
            var wrapT = ToTextureWrapMode(textures[textureIndex].WrapV);
            var pspFilter = pspMaterial?.State.TextureFilter;
            if (wiiCoverage is not null)
            {
                if (wiiCoverage.MipLevels.Count > 1)
                {
                    SetMaterialExtra(builder, WiiGxCoverageMipExport.MaterialKey, JsonValue.Create(textureIndex));
                }
                channel.Texture.WithSampler(wrapS, wrapT, wiiCoverage.Source.MaxMip == 0
                    ? TextureMipMapFilter.LINEAR : TextureMipMapFilter.LINEAR_MIPMAP_NEAREST,
                    TextureInterpolationFilter.LINEAR);
            }
            else if (wiiOverlay is not null)
            {
                channel.Texture.WithSampler(wrapS, wrapT, TextureMipMapFilter.LINEAR, TextureInterpolationFilter.LINEAR);
            }
            else if (PspGeMaterialRenderMetadata.IsPortableFilter(pspFilter))
            {
                var minFilter = (pspFilter!.Value & 7) switch
                {
                    0 => TextureMipMapFilter.NEAREST,
                    1 => TextureMipMapFilter.LINEAR,
                    4 => TextureMipMapFilter.NEAREST_MIPMAP_NEAREST,
                    5 => TextureMipMapFilter.LINEAR_MIPMAP_NEAREST,
                    6 => TextureMipMapFilter.NEAREST_MIPMAP_LINEAR,
                    _ => TextureMipMapFilter.LINEAR_MIPMAP_LINEAR
                };
                channel.Texture.WithSampler(wrapS, wrapT, minFilter,
                    (pspFilter.Value & 0x100) != 0
                        ? TextureInterpolationFilter.LINEAR
                        : TextureInterpolationFilter.NEAREST);
            }
            else if (textures[textureIndex].NearestFilter)
            {
                channel.Texture.WithSampler(
                    wrapS, wrapT,
                    TextureMipMapFilter.NEAREST, TextureInterpolationFilter.NEAREST);
            }
            else
            {
                channel.Texture.WithSampler(wrapS, wrapT);
            }
        }

        switch (material.AlphaMode)
        {
            case ModelAlphaMode.Mask:
                var cutoff = material.NativeMetadata is [NextGenSkinAlphaMetadata skin]
                    ? skin.ProvingGroundPreviewCutoff ?? material.AlphaCutoff
                    : P8Ps3ParkCoverage.MaskCutoff(material) ?? material.AlphaCutoff;
                builder.WithAlpha(AlphaMode.MASK, cutoff);
                break;
            case ModelAlphaMode.Blend:
                builder.WithAlpha(AlphaMode.BLEND);
                break;
        }

        // PS2 additive/subtractive bakes publish their class in material
        // extras: PS2 material names never match the PSX __st suffix the
        // viewer's additive path keys on, so correctly baked glow sheets
        // composited as source-alpha in-app (B11 / triage follow-up 4).
        if (material.AlphaMode == ModelAlphaMode.Blend)
        {
            foreach (var metadata in material.NativeMetadata)
            {
                if (metadata is not Ps2GsRenderMetadata { Alpha: { } alphaReg })
                {
                    continue;
                }

                var bakeClass = Ps2GeomRenderSemantics.ClassifyPortableBakeClass((byte)(alphaReg & 0xFF));
                if (bakeClass != "none")
                {
                    SetMaterialExtra(
                        builder,
                        "neversoftBlendClass",
                        JsonValue.Create(bakeClass));
                }

                // No unlit handling needed here: RenderMaterial.Unlit defaults
                // TRUE, so every PS2 material (subtractive bakes included)
                // already ships KHR_materials_unlit unless a writer opts into
                // lighting — a darkening layer never picks up specular sheen.

                break;
            }
        }

        foreach (var metadata in material.NativeMetadata)
        {
            if (metadata is NgcWiiOverlayRenderMetadata overlay)
            {
                SetMaterialExtra(builder, WiiGxOverlayExport.MaterialKey, JsonSerializer.SerializeToNode(
                    overlay.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is NgcWiiFourLayerRenderMetadata fourLayer)
            {
                SetMaterialExtra(builder, WiiGxFourLayerExport.MaterialKey, JsonSerializer.SerializeToNode(
                    fourLayer.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is NgcWiiIndirectInputsMetadata indirect)
            {
                SetMaterialExtra(builder, WiiGxIndirectExport.MaterialKey, JsonSerializer.SerializeToNode(
                    indirect.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is NgcWiiCoverageRenderMetadata coverage)
            {
                SetMaterialExtra(builder, "neversoftWiiGxCoverage", JsonSerializer.SerializeToNode(
                    coverage.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is NextGenSkinAlphaMetadata skinAlpha)
            {
                SetMaterialExtra(builder, skinAlpha.GltfExtrasKey, JsonSerializer.SerializeToNode(
                    skinAlpha.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is ProvingGroundXenBlendCoverage pgXen)
            {
                SetMaterialExtra(builder, "neversoftPgXenBlendCoverage", JsonSerializer.SerializeToNode(
                    pgXen.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is ProvingGroundXenWibble wibble)
            {
                SetMaterialExtra(builder, "neversoftPgXenWibble", JsonSerializer.SerializeToNode(
                    wibble.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is P8Ps3ParkMaterialRenderMetadata park)
            {
                SetMaterialExtra(builder, "neversoftP8Ps3ParkMaterial", JsonSerializer.SerializeToNode(
                    park.ToDictionary(), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }

            if (metadata is GbaDhjCourseMaterialMetadata course)
            {
                SetMaterialExtra(builder, "neversoftGbaDhjCourseMaterial", JsonSerializer.SerializeToNode(
                    NativeRenderMetadataJson.ToDictionary(course), NativeRenderMetadataJsonContext.Default.NativeMetadata));
                continue;
            }
            if (metadata is PspGeMaterialRenderMetadata psp)
            {
                var pspValue = JsonSerializer.SerializeToNode(
                    NativeRenderMetadataJson.ToDictionary(psp),
                    NativeRenderMetadataJsonContext.Default.NativeMetadata);
                SetMaterialExtra(builder, "neversoftPspGeMaterial", pspValue);
                continue;
            }

            if (metadata is not ThawXenV3MaterialRenderMetadata thawXen)
            {
                continue;
            }

            var value = JsonSerializer.SerializeToNode(
                NativeRenderMetadataJson.ToDictionary(thawXen),
                NativeRenderMetadataJsonContext.Default.NativeMetadata);
            SetMaterialExtra(builder, "neversoftThawXenMaterial", value);
            break;
        }

        return builder;
    }

    internal static void SetMaterialExtra(
        MaterialBuilder builder,
        string name,
        JsonNode? value)
    {
        if (builder.Extras is not JsonObject extras)
        {
            extras = new JsonObject();
            if (builder.Extras != null)
            {
                // glTF permits any JSON value in extras. Preserve an existing
                // non-object value instead of discarding it when adding the
                // Neversoft material namespace.
                extras["neversoftOriginalExtras"] = builder.Extras.DeepClone();
            }

            builder.Extras = extras;
        }

        extras[name] = value;
    }

    private static byte[] ProcessTextureForPortableGltf(RenderMaterial material, byte[] pngBytes)
    {
        foreach (var metadata in material.NativeMetadata)
        {
            if (metadata is not Ps2GsRenderMetadata { Alpha: { } alpha })
            {
                continue;
            }

            var alphaBlend = (byte)(alpha & 0xFF);
            var aField = alphaBlend & 0x03;
            var bField = (alphaBlend >> 2) & 0x03;
            var cField = (alphaBlend >> 4) & 0x03;
            var dField = (alphaBlend >> 6) & 0x03;
            var fixScale = Math.Clamp(((alpha >> 32) & 0xFF) / 128f, 0f, 1f);
            var isAdditive = aField == 0 && bField == 2 && dField == 1 && cField is 0 or 2;
            var isSubtractive = aField == 2 && bField == 0 && dField == 1 && cField is 0 or 2;
            if (isAdditive)
            {
                var converted = MeshTextureHelper.ConvertAdditiveBlendTexture(pngBytes);
                return cField == 2
                    ? MeshTextureHelper.ScaleTextureAlpha(converted, fixScale)
                    : converted;
            }

            if (isSubtractive)
            {
                var converted = MeshTextureHelper.ConvertBlendTexture(pngBytes, 0, 0, 0);
                var scale = cField == 2 ? Ps2SubtractiveAlphaScale * fixScale : Ps2SubtractiveAlphaScale;
                return MeshTextureHelper.ScaleTextureAlpha(converted, scale);
            }
        }

        return pngBytes;
    }

    private static TextureWrapMode ToTextureWrapMode(ModelTextureWrap wrap)
    {
        return wrap switch
        {
            ModelTextureWrap.ClampToEdge => TextureWrapMode.CLAMP_TO_EDGE,
            ModelTextureWrap.MirroredRepeat => TextureWrapMode.MIRRORED_REPEAT,
            _ => TextureWrapMode.REPEAT
        };
    }

    private static int AddTriangles<TMaterial>(
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TMaterial, VertexEmpty> prim,
        ModelPrimitive primitive,
        Func<ModelPrimitive, int, VertexBuilder<VertexPositionNormal, TMaterial, VertexEmpty>>? makeVertex = null)
        where TMaterial : struct, IVertexMaterial
    {
        makeVertex ??= RigidUvLayout.MakeVertex<TMaterial>;
        ValidateCompleteTriangleIndices(primitive);
        primitive.WiiFourLayerUvs?.Validate(primitive);
        primitive.WiiGxBasis?.Validate(primitive);
        if (primitive.SecondaryTexCoords is { } uvs && uvs.Length != primitive.Vertices.Length)
            throw new InvalidDataException($"Mesh primitive '{primitive.Name}' has an incomplete second UV set.");
        var triangles = 0;
        for (var i = 0; i + 2 < primitive.Indices.Length; i += 3)
        {
            var ia = primitive.Indices[i];
            var ib = primitive.Indices[i + 1];
            var ic = primitive.Indices[i + 2];
            if ((uint)ia >= (uint)primitive.Vertices.Length ||
                (uint)ib >= (uint)primitive.Vertices.Length ||
                (uint)ic >= (uint)primitive.Vertices.Length)
            {
                continue;
            }

            prim.AddTriangle(
                makeVertex(primitive, ia),
                makeVertex(primitive, ib),
                makeVertex(primitive, ic));
            triangles++;
        }

        return triangles;
    }

    /// <summary>
    ///     Emits a mesh's morph targets. The toolkit keys a delta by the base
    ///     vertex's GEOMETRY (position + normal), so two source vertices that
    ///     share both necessarily share a delta. That is exact when they never
    ///     move apart — which is what <see cref="ModelMorphTarget" /> producers
    ///     must guarantee — so a disagreement is a decode error rather than a
    ///     rounding artefact, and the mesh is left un-morphed rather than
    ///     silently tearing.
    /// </summary>
    private static void AddMorphTargets<TMaterial>(
        MeshBuilder<VertexPositionNormal, TMaterial, VertexEmpty> mesh, ModelMesh modelMesh)
        where TMaterial : struct, IVertexMaterial
    {
        var targetCount = modelMesh.Primitives.Count > 0
            ? modelMesh.Primitives[0].MorphTargets?.Count ?? 0
            : 0;
        if (targetCount == 0)
        {
            return;
        }

        if (modelMesh.Primitives.Any(p => (p.MorphTargets?.Count ?? 0) != targetCount))
        {
            return;
        }

        for (var target = 0; target < targetCount; target++)
        {
            var builder = mesh.UseMorphTarget(target);
            var assigned = new Dictionary<VertexPositionNormal, Vector3>();
            foreach (var primitive in modelMesh.Primitives)
            {
                var deltas = primitive.MorphTargets![target].PositionDeltas;
                for (var v = 0; v < primitive.Vertices.Length && v < deltas.Length; v++)
                {
                    var key = MakeVertex(primitive.Vertices[v]).Geometry;
                    if (assigned.TryGetValue(key, out var existing))
                    {
                        if (Vector3.DistanceSquared(existing, deltas[v]) > 1e-6f)
                        {
                            return;
                        }

                        continue;
                    }

                    assigned[key] = deltas[v];
                    builder.SetVertexDelta(key, new VertexGeometryDelta(deltas[v], Vector3.Zero, Vector3.Zero));
                }
            }
        }
    }

    private static GltfVertex MakeVertex(ModelVertex vertex)
    {
        return new GltfVertex(
            new VertexPositionNormal(vertex.Position, vertex.Normal),
            new HighPrecisionVertexColor1Texture1(vertex.Color, vertex.TexCoord));
    }

    private static int AddPsxAnimatedTriangles(
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, PsxAnimatedVertexColor1Texture1, VertexEmpty> prim,
        ModelPrimitive primitive)
    {
        ValidateCompleteTriangleIndices(primitive);
        var triangles = 0;
        for (var i = 0; i + 2 < primitive.Indices.Length; i += 3)
        {
            var ia = primitive.Indices[i];
            var ib = primitive.Indices[i + 1];
            var ic = primitive.Indices[i + 2];
            if ((uint)ia >= (uint)primitive.Vertices.Length ||
                (uint)ib >= (uint)primitive.Vertices.Length ||
                (uint)ic >= (uint)primitive.Vertices.Length)
            {
                continue;
            }

            prim.AddTriangle(
                MakePsxAnimatedVertex(primitive.Vertices[ia]),
                MakePsxAnimatedVertex(primitive.Vertices[ib]),
                MakePsxAnimatedVertex(primitive.Vertices[ic]));
            triangles++;
        }

        return triangles;
    }

    private static PsxAnimatedGltfVertex MakePsxAnimatedVertex(ModelVertex vertex)
    {
        return new PsxAnimatedGltfVertex(
            new VertexPositionNormal(vertex.Position, vertex.Normal),
            new PsxAnimatedVertexColor1Texture1(vertex));
    }

    private static void ValidateCompleteTriangleIndices(ModelPrimitive primitive)
    {
        if (primitive.Indices.Length % 3 != 0)
        {
            throw new InvalidDataException(
                $"Mesh primitive '{primitive.Name}' has {primitive.Indices.Length} indices; " +
                "triangle indices must contain complete triples.");
        }
    }
}
