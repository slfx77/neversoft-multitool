// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Describes the admitted PSX surfaces to the Shared GPU route.</summary>
internal static class PsxGpuProgramWriter
{
    private static readonly ScenePs1GpuProgram DisplayProgram = ScenePs1GpuProgram.CreateDisplay(
        new SceneMaterialRule("neversoft.psx.v6-display", SceneValueProvenance.ReverseEngineered,
            "Neversoft revision-6 display-color modulation and alpha coverage."));

    private static readonly SceneMaterialRule PacketRule = new("neversoft.psx.packet",
        SceneValueProvenance.ReverseEngineered, "Neversoft revision-3 and revision-4 packet shading.");

    private static readonly SceneMaterialRule OrderingRule = new("neversoft.psx.ordering-table",
        SceneValueProvenance.ReverseEngineered, "Level ordering-table corners, bias and submission order.");

    private static readonly SceneBlendEquation Modulate = new(
        new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.DestinationColor),
        SceneBlendTerm.Zero, clamp: false);

    private static readonly SceneBlendEquation Replace = new(SceneBlendTerm.One, SceneBlendTerm.Zero,
        clamp: false);
    private static readonly SceneBlendState OpaqueBlend = new(Replace, Replace, enabled: false);
    private static readonly SceneAlphaTest NoAlphaTest = new(SceneCompareFunction.Always, 0, enabled: false);

    internal static SharedModelDocument AttachDisplay(SharedModelDocument scene) =>
        Copy(scene, scene.Meshes, scene.Materials.Select(static material => WithProgram(material, DisplayProgram)));

    internal static SharedModelDocument? AttachPackets(SharedModelDocument scene, ModelDocument source,
        ushort revision, PsxSceneOrdering? ordering)
    {
        var displayTarget = PsxPacketBlend.HasBlend(scene);
        var interpolation = revision == 3 ? SceneTextureCoordinateInterpolation.PerspectiveCorrect
            : SceneTextureCoordinateInterpolation.ScreenLinear;
        var materials = scene.Materials.Select(material =>
        {
            ScenePs1GpuBlendRate? rate = PsxPacketBlend.TryReadRate(material, out var value)
                ? (ScenePs1GpuBlendRate)value
                : null;
            return WithProgram(material, new ScenePs1GpuProgram(PacketRule, interpolation, dither: true,
                displayTarget, rate));
        });
        if (ordering is null)
        {
            var meshes = scene.Meshes.Select(mesh => new SceneMesh(mesh.Name,
                mesh.Primitives.Select(static primitive => WithPacketStreams(primitive, null)),
                mesh.ExtrasJson, mesh.MorphWeights));
            return Copy(scene, meshes, materials);
        }

        var ordered = AttachOrdering(scene, source, ordering);
        return ordered is { } placement ? Copy(scene, placement.Meshes, materials, placement.Nodes) : null;
    }

    private static SharedModelDocument Copy(SharedModelDocument scene, IEnumerable<SceneMesh> meshes,
        IEnumerable<SceneMaterial> materials, IEnumerable<SceneNode>? nodes = null) =>
        new(scene.SourceFormat, scene.Name, scene.Scenes, nodes ?? scene.Nodes, meshes,
            materials, scene.Images, scene.Samplers, scene.Animations, scene.DefaultSceneIndex,
            scene.SourceIdentity, scene.ExtrasJson, scene.Skins, scene.Diagnostics, scene.Units,
            scene.SourceBasis, scene.NativeStates, scene.LayerSets, scene.Palettes, scene.Cameras)
        {
            SourceProvenance = scene.SourceProvenance,
            ReflectedFaces = scene.ReflectedFaces
        };

    private static (List<SceneMesh> Meshes, SceneNode[] Nodes)? AttachOrdering(SharedModelDocument scene,
        ModelDocument source, PsxSceneOrdering ordering)
    {
        var rule = new ScenePs1OrderingRule(OrderingRule, ordering.DepthScale,
            ordering.ClampsNegativeDepth ? ScenePs1OrderingNegativeDepth.FirstEntry : ScenePs1OrderingNegativeDepth.LastEntry,
            entryCount: PsxOrderingTable.EntryCount, backgroundDepth: PsxOrderingTable.BackgroundDepth,
            farEntries: PsxSceneOrdering.FarEntries, farEntriesPerDoubling: PsxSceneOrdering.FarEntriesPerDoubling);
        var meshes = scene.Meshes.ToList();
        var nodes = scene.Nodes.ToArray();
        var placed = new bool[meshes.Count];
        var native = (PsxNativeSource)source.NativeSource!;
        for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
        {
            var node = nodes[nodeIndex];
            if (node.MeshIndex is not { } meshIndex)
            {
                continue;
            }

            var mesh = scene.Meshes[meshIndex];
            var primitives = new ScenePrimitive[mesh.Primitives.Count];
            for (var primitiveIndex = 0; primitiveIndex < primitives.Length; primitiveIndex++)
            {
                var primitive = mesh.Primitives[primitiveIndex];
                var sourcePrimitive = source.Meshes[meshIndex].Primitives[primitiveIndex];
                var faces = native.OrderingFaces.Find(sourcePrimitive);
                var first = ordering.FirstRecord(nodeIndex, meshIndex, primitiveIndex);
                if (primitive.Indices.Count != 0 && (faces is null || first is null))
                {
                    return null;
                }

                var records = faces is not null && first is { } record
                    ? CopyOrder(rule, faces, ordering.Records, record)
                    : null;
                primitives[primitiveIndex] = WithPacketStreams(primitive, records);
            }
            var ordered = new SceneMesh(mesh.Name, primitives, mesh.ExtrasJson, mesh.MorphWeights);
            if (placed[meshIndex])
            {
                // One mesh placed several times can have a different submission rank at each node.
                nodes[nodeIndex] = CopyPlacement(node, meshes.Count);
                meshes.Add(ordered);
            }
            else
            {
                placed[meshIndex] = true;
                meshes[meshIndex] = ordered;
            }
        }

        if (Array.IndexOf(placed, false) < 0)
        {
            return (meshes, nodes);
        }

        // A refused sky node can leave its original mesh in the source scene. Only placed meshes
        // have ordering records. Keep the nodes as placeholders and omit their unused meshes.
        var remap = new int[meshes.Count];
        var drawn = new List<SceneMesh>(meshes.Count);
        for (var meshIndex = 0; meshIndex < meshes.Count; meshIndex++)
        {
            if (meshIndex >= placed.Length || placed[meshIndex])
            {
                remap[meshIndex] = drawn.Count;
                drawn.Add(meshes[meshIndex]);
            }
        }

        for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
        {
            if (nodes[nodeIndex].MeshIndex is { } meshIndex && remap[meshIndex] != meshIndex)
            {
                nodes[nodeIndex] = CopyPlacement(nodes[nodeIndex], remap[meshIndex]);
            }
        }

        return (drawn, nodes);
    }

    private static SceneNode CopyPlacement(SceneNode node, int meshIndex) =>
        new(node.Name, node.LocalTransform, node.Children, meshIndex, node.ExtrasJson, node.SkinIndex,
            node.Presentation, node.MorphWeights, node.CameraIndex)
        {
            Visible = node.Visible,
            RestPoseProvenance = node.RestPoseProvenance,
            Role = node.Role
        };

    private static ScenePs1Ordering CopyOrder(ScenePs1OrderingRule rule, PsxOrderingFaces faces,
        uint[] oldRecords, int first)
    {
        var count = faces.TriangleFaces.Length;
        var corners = new float[checked(count * ScenePs1Ordering.CornerValues)];
        var biases = new int[count];
        var ranks = new int[count];
        for (var triangle = 0; triangle < count; triangle++)
        {
            var face = faces.TriangleFaces[triangle];
            Array.Copy(faces.Corners, face * ScenePs1Ordering.CornerValues, corners,
                triangle * ScenePs1Ordering.CornerValues, ScenePs1Ordering.CornerValues);
            var record = (first + triangle) * PsxSceneOrdering.RecordWords;
            biases[triangle] = unchecked((int)oldRecords[record + 3]);
            ranks[triangle] = checked((int)oldRecords[record + 7]);
        }

        return new ScenePs1Ordering(rule, corners, biases, ranks);
    }

    private static ScenePrimitive WithPacketStreams(ScenePrimitive primitive, ScenePs1Ordering? ordering)
    {
        var attributes = primitive.Attributes.ToArray();
        attributes[0] = WithSemantic(attributes[0], ScenePs1GpuProgram.PacketColorSemantic);
        attributes[1] = WithSemantic(attributes[1], ScenePs1GpuProgram.PrimitiveFlagsSemantic);
        return new ScenePrimitive(primitive.Name, primitive.Vertices, primitive.Indices, primitive.MaterialIndex,
            primitive.ColorEncoding, primitive.MorphTargets, primitive.ExtrasJson, primitive.SkinInfluences,
            primitive.Tangents, primitive.AdditionalTextureCoordinates, primitive.NormalMode)
        {
            Attributes = attributes,
            PrimaryColorAttributeIndex = primitive.PrimaryColorAttributeIndex,
            Purpose = primitive.Purpose,
            NormalProvenance = primitive.NormalProvenance,
            Ps1Ordering = ordering
        };
    }

    private static SceneAttributeStream WithSemantic(SceneAttributeStream stream, string semantic) =>
        new(stream.Name, semantic, stream.Domain, stream.ComponentType, stream.Components, stream.Count,
            stream.CopyContent(), stream.Normalized, stream.ColorSpace, stream.ColorSpaceProvenance,
            stream.ColorSpaceEvidence, stream.ByteStride);

    private static SceneMaterial WithProgram(SceneMaterial material, ScenePs1GpuProgram program)
    {
        SceneTextureLayer[] layers = material.Texture is { } binding
            ? [new SceneTextureLayer(SceneTextureLayerRole.BaseColor, binding, SceneTextureSwizzle.Identity,
                Modulate, Modulate, Vector4.One, Vector4.One)]
            : [];
        var source = new SceneMaterialSource(material.BaseColor, material.Unlit, material.LightingModel, layers)
        {
            Ps1Gpu = program
        };
        var state = new SceneRenderState(
            blend: OpaqueBlend,
            alphaTest: material.AlphaMode == SceneAlphaMode.Mask
                ? new SceneAlphaTest(SceneCompareFunction.GreaterEqual, material.AlphaCutoff)
                : NoAlphaTest,
            cull: material.DoubleSided ? SceneCullMode.None : SceneCullMode.Back,
            frontFace: material.DoubleSided ? null : SceneFaceWinding.CounterClockwise,
            drawOrder: material.RenderState?.DrawOrder);
        return SceneMaterial.FromSource(material.Name, source, state, material.ExtrasJson);
    }
}
