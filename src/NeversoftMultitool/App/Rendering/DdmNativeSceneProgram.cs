// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Binds the existing world composition to its original transparent sphere queue.</summary>
internal static class DdmNativeSceneProgram
{
    /// <summary>Declares exact selected base and detail uses before Shared prepares any image or sampler.</summary>
    internal static NativeSceneTextureDeclarations? CreateTextures(ModelDocument document)
    {
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(document, useSourceCoordinates: true);
        var pose = evaluator.CreateWorkspace(document.DefaultSceneIndex);
        evaluator.EvaluateRest(pose);
        var entries = new List<NativeSceneTextureDeclaration>();
        var selected = new HashSet<(int Mesh, int Primitive)>();
        foreach (var instance in pose.Instances)
        {
            if (!selected.Add((instance.MeshIndex, instance.PrimitiveIndex)))
            {
                continue;
            }
            var primitive = document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            var material = document.Materials[primitive.MaterialIndex!.Value];
            if (material.Texture is { } basis)
            {
                entries.Add(new NativeSceneTextureDeclaration(instance.MeshIndex, instance.PrimitiveIndex, basis, true));
            }
            if (DdmNativeMaterial.Read(document, material).Detail is { } detail && detail != material.Texture)
            {
                entries.Add(new NativeSceneTextureDeclaration(instance.MeshIndex, instance.PrimitiveIndex, detail, true));
            }
        }
        return entries.Count == 0 ? null : new NativeSceneTextureDeclarations(document, document.DefaultSceneIndex, entries);
    }

    /// <summary>Retains original reverse-split submission and placed authored spheres for transparent sorting.</summary>
    internal static NativeSceneDrawSchedule? CreateSchedule(ModelDocument document)
    {
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(document, useSourceCoordinates: true);
        var pose = evaluator.CreateWorkspace(document.DefaultSceneIndex);
        evaluator.EvaluateRest(pose);
        var entries = new List<NativeSceneDrawScheduleEntry>();
        var background = new List<int>();
        // The original draw loop visits placements forward and each object's material splits backward.
        foreach (var group in pose.Instances.Select((instance, index) => (instance, index)).GroupBy(static row => row.instance.NodeIndex))
        {
            foreach (var row in group.Reverse())
            {
                if (document.Nodes[row.instance.NodeIndex].Presentation?.IsSky == true)
                    background.Add(row.index);
                var primitive = document.Meshes[row.instance.MeshIndex].Primitives[row.instance.PrimitiveIndex];
                var material = document.Materials[primitive.MaterialIndex!.Value];
                if (material.AlphaMode is not (SceneAlphaMode.Blend or SceneAlphaMode.Additive))
                {
                    continue;
                }
                var state = DdmNativeMaterial.Read(document, material);
                var matrix = pose.WorldMatrices.Span[row.instance.NodeIndex];
                if (!Matrix4x4.Decompose(matrix, out var scale, out _, out _) ||
                    MathF.Abs(MathF.Abs(scale.X) - MathF.Abs(scale.Y)) > 0.00001f ||
                    MathF.Abs(MathF.Abs(scale.X) - MathF.Abs(scale.Z)) > 0.00001f)
                {
                    throw new InvalidDataException("The DDM authored sphere requires a rigid or uniformly scaled placement.");
                }
                entries.Add(new NativeSceneDrawScheduleEntry(row.index, row.instance,
                    Vector3.Transform(state.SphereCenter, matrix), state.SphereRadius * MathF.Abs(scale.X), entries.Count));
            }
        }
        return entries.Count == 0 && background.Count == 0 ? null
            : new NativeSceneDrawSchedule(document, document.DefaultSceneIndex, entries, background);
    }
}
#endif
