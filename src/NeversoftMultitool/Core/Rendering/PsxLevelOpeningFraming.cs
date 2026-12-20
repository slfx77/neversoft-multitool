// SPDX-License-Identifier: 0BSD
using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Fits the opening PlayStation level view to each visible piece of scenery.</summary>
internal sealed class PsxLevelOpeningFraming(Bounds3 bounds, IReadOnlyList<Bounds3> scenery)
{
    private const float OpeningAngle = 35 * MathF.PI / 180;
    private const float Padding = 1.15f;
    private static readonly Vector3 TowardEye = new(
        MathF.Cos(OpeningAngle) * MathF.Sin(OpeningAngle),
        MathF.Sin(OpeningAngle),
        MathF.Cos(OpeningAngle) * MathF.Cos(OpeningAngle));

    internal Bounds3 Bounds => bounds;

    /// <summary>Measures the visible, fixed geometry once while preparing the preview.</summary>
    internal static PsxLevelOpeningFraming? Measure(ModelDocument scene, IReadOnlyDictionary<string, bool>? layerStates,
        CancellationToken token)
    {
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, 256L * 1024 * 1024, token, maximumAnimationLayers: 1);
        evaluator.EvaluateRest(pose, token);
        var layers = layerStates is null ? null : new SceneLayerVisibility(scene, layerStates);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, layers, token);
        var scenery = new List<Bounds3>();
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);

        for (var instanceIndex = 0; instanceIndex < pose.Instances.Count; instanceIndex++)
        {
            token.ThrowIfCancellationRequested();
            var instance = pose.Instances[instanceIndex];
            if (layers?.IsNodeShown(instance.NodeIndex) == false || !pose.IsNodeVisible(instance.NodeIndex) ||
                presentation.IsSky(instance.NodeIndex) || presentation.IsBillboard(instance.NodeIndex))
            {
                continue;
            }

            var indices = scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex].Indices;
            if (indices.Count == 0)
            {
                continue;
            }

            var positions = pose.GetWorldPositions(instanceIndex).Span;
            var low = new Vector3(float.PositiveInfinity);
            var high = new Vector3(float.NegativeInfinity);
            for (var index = 0; index < indices.Count; index++)
            {
                if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
                var position = positions[indices[index]];
                low = Vector3.Min(low, position);
                high = Vector3.Max(high, position);
            }

            scenery.Add(new Bounds3(low, high));
            minimum = Vector3.Min(minimum, low);
            maximum = Vector3.Max(maximum, high);
        }

        return scenery.Count == 0 ? null : new PsxLevelOpeningFraming(new Bounds3(minimum, maximum), scenery);
    }

    /// <summary>Fits every piece's corners through both apertures at the measured viewport aspect.</summary>
    internal CameraPose Fit(float aspect, float verticalFov)
    {
        var verticalSlope = MathF.Tan(verticalFov / 2) / Padding;
        var horizontalSlope = verticalSlope * aspect;
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, TowardEye));
        var up = Vector3.Cross(TowardEye, right);
        var clearance = Math.Max(bounds.Radius * 0.002, 0.02);
        var distance = clearance;

        foreach (var mesh in scenery)
        {
            for (var corner = 0; corner < 8; corner++)
            {
                var point = new Vector3((corner & 1) == 0 ? mesh.Minimum.X : mesh.Maximum.X,
                    (corner & 2) == 0 ? mesh.Minimum.Y : mesh.Maximum.Y,
                    (corner & 4) == 0 ? mesh.Minimum.Z : mesh.Maximum.Z) - bounds.Center;
                var aperture = Math.Max(Math.Abs(Vector3.Dot(point, right)) / horizontalSlope,
                    Math.Abs(Vector3.Dot(point, up)) / verticalSlope);
                distance = Math.Max(distance, Vector3.Dot(point, TowardEye) + Math.Max(clearance, aperture));
            }
        }

        return CameraPose.LookAt(bounds.Center + (float)distance * TowardEye, bounds.Center, Vector3.UnitY);
    }
}
